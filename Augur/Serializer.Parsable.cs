using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur;

/// <summary>
/// The literal forms of a value that round-trips through a parse contract.
/// IParsable&lt;TSelf&gt; writes the value's invariant string form back
/// through its static Parse(string); IUtf8SpanParsable&lt;TSelf&gt; writes
/// the UTF-8 bytes of that form back through the contract's byte parse, for
/// the types whose only parse path is bytes - Rune - or that carry no static
/// Parse(string). The generator targets netstandard2.0, where neither
/// interface exists, so both are matched by name and probed by reflection,
/// the same pattern the container families use.
/// </summary>
internal static partial class Serializer
{
    private const string ParsableContract = "System.IParsable`1";
    private const string Utf8SpanParsableContract = "System.IUtf8SpanParsable`1";

    // The helper the generated code carries for the byte form: a static
    // abstract interface member can only be accessed on a type parameter
    // (CS8926), so a value whose parse path is the contract's bytes has no
    // literal the receiver could name without one.
    internal const string Utf8HelperName = "AugurParseUtf8";

    private static readonly ConcurrentDictionary<Type, MethodInfo?> StringParses = new();

    private static readonly ConcurrentDictionary<Type, MethodInfo?> Utf8Probes = new();

    // The contract's byte parse, as a closed delegate: a ReadOnlySpan<byte>
    // parameter cannot cross reflection's object array, so the probe reaches
    // the parse through the runner below, which holds the delegate typed and
    // lets the call site convert the bytes to a span itself.
    private delegate TReturn ParseUtf8<TReturn>(
        ReadOnlySpan<byte> bytes,
        IFormatProvider? provider
    );

    // Instantiated once per byte-form type through MakeGenericType, which
    // needs no constraint: the contract the type carries is found by name at
    // runtime, the same way the gate finds it.
    private static class Utf8Runner<T>
    {
        public static bool TryParse(byte[] bytes, object? value, out object? result)
        {
            var parse = FindUtf8Parse(typeof(T));
            if (parse is null)
            {
                result = null;
                return false;
            }

            var probe = (ParseUtf8<T>)parse.CreateDelegate(typeof(ParseUtf8<T>));
            result = probe(bytes, null);
            return Equals(result, value);
        }
    }

    // The contract's Parse as the type implements it. The interface's own
    // method makes a broken delegate stub - a static abstract member invoked
    // through the interface crashes - so the runner names the implementing
    // method on the type and delegates from there: the explicit implementation
    // a parse contract leaves on the type is the only callable form.
    private static MethodInfo? FindUtf8Parse(Type type) =>
        type.GetMethods(
                BindingFlags.Static
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.DeclaredOnly
            )
            .SingleOrDefault(m =>
                m.ReturnType == type
                && m.GetParameters() is System.Reflection.ParameterInfo[] parameters
                && parameters.Length == 2
                && parameters[0].ParameterType == typeof(ReadOnlySpan<byte>)
                && parameters[1].ParameterType == typeof(IFormatProvider)
            );

    /// <summary>
    /// Whether a value of <paramref name="type" /> has a literal form through
    /// one of the parse contracts: the string form when the type carries a
    /// static Parse(string), or the UTF-8 byte form when it implements
    /// IUtf8SpanParsable&lt;TSelf&gt;. A type implementing IParsable&lt;TSelf&gt;
    /// with no static Parse and no byte contract has no literal form.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True when <see cref="RenderParsable" /> can handle the type.</returns>
    internal static bool HasParseLiteralForm(Type type)
    {
        var isParsable = FindParsableContract(type, ParsableContract) is not null;
        var isUtf8SpanParsable = FindParsableContract(type, Utf8SpanParsableContract) is not null;

        return (isParsable || isUtf8SpanParsable)
            && (StringParse(type) is not null || isUtf8SpanParsable);
    }

    /// <summary>
    /// Renders a value of the parse contracts as its parse literal, or false
    /// when the type belongs to neither contract. Every value is probed first:
    /// the literal is only as good as the round-trip it reproduces, and a
    /// value that does not round-trip is refused instead of mis-rendered.
    /// </summary>
    /// <param name="builder">The literal builder to write into.</param>
    /// <param name="value">The frozen value.</param>
    /// <param name="type">The runtime type of the value.</param>
    /// <returns>True when the type is one of the parse contracts.</returns>
    internal static bool RenderParsable(StringBuilder builder, object value, Type type)
    {
        if (!HasParseLiteralForm(type))
        {
            return false;
        }

        if (StringParse(type) is not null)
        {
            RenderStringForm(builder, value, type);
            return true;
        }

        RenderUtf8Form(builder, value, type);
        return true;
    }

    // The string form: the consumer parses the value's own text back, so the
    // literal is exactly the probe's input - and the probe is exactly the
    // literal's semantics.
    private static void RenderStringForm(StringBuilder builder, object value, Type type)
    {
        var text = RoundTripText(value, type);
        object? parsed = null;
        try
        {
            parsed = StringParse(type)!.Invoke(null, new object?[] { text });
        }
        catch (TargetInvocationException)
        {
            // A Parse that throws on the text is a value that does not
            // round-trip, not a failure the build should report twice.
        }

        if (!Equals(parsed, value))
        {
            throw new NotSupportedException(
                "the value '"
                    + TruncateForDiagnostic(text)
                    + "' of type '"
                    + TypeName(type)
                    + "' does not round-trip through Parse"
            );
        }

        builder
            .Append(TypeName(type))
            .Append(".Parse(")
            .Append(SyntaxFactory.Literal(text).ToString())
            .Append(')');
    }

    // The byte form: the contract's Parse reads the UTF-8 bytes of the
    // value's text, which is what the generated helper reproduces - the
    // probe and the helper share one path, Encoding.UTF8.GetBytes.
    private static void RenderUtf8Form(StringBuilder builder, object value, Type type)
    {
        var text = RoundTripText(value, type);
        var bytes = Encoding.UTF8.GetBytes(text);
        var probe = Utf8ProbeFor(type);
        var args = new object?[] { bytes, value, null };
        bool roundTripped;
        try
        {
            roundTripped = probe is not null && (bool)probe.Invoke(null, args)!;
        }
        catch (TargetInvocationException)
        {
            // The contract's Parse throws on bytes that name no value.
            roundTripped = false;
        }

        if (!roundTripped)
        {
            throw new NotSupportedException(
                "the value '"
                    + TruncateForDiagnostic(text)
                    + "' of type '"
                    + TypeName(type)
                    + "' does not round-trip through its UTF-8 form"
            );
        }

        builder
            .Append(Utf8HelperName)
            .Append('<')
            .Append(TypeName(type))
            .Append(">(")
            .Append(SyntaxFactory.Literal(text).ToString())
            .Append(')');
    }

    // The text the parse contracts read back: the invariant form when the
    // type carries a format-provider overload, and the value's own string
    // form otherwise. Guid and the byte-form types have no provider overload,
    // and their default form is already culture-free.
    private static string RoundTripText(object value, Type type)
    {
        var withProvider = type.GetMethod("ToString", new[] { typeof(IFormatProvider) });
        return withProvider is not null
            ? (string)withProvider.Invoke(value, new object?[] { CultureInfo.InvariantCulture })!
            : value.ToString() ?? string.Empty;
    }

    // The static Parse(string) the literal names, matched once per type: the
    // exact-type lookup picks the single-argument overload out of the format
    // overloads every BCL parse type carries.
    private static MethodInfo? StringParse(Type type) =>
        StringParses.GetOrAdd(
            type,
            static candidate =>
                candidate.GetMethod(
                    "Parse",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(string) },
                    modifiers: null
                )
        );

    // The runner's TryParse, matched once per type: the bytes and the value
    // cross the reflection boundary as boxable arguments, and the runner does
    // the span work inside a typed call site.
    private static MethodInfo? Utf8ProbeFor(Type type) =>
        Utf8Probes.GetOrAdd(
            type,
            static candidate =>
                typeof(Utf8Runner<>).MakeGenericType(candidate).GetMethod("TryParse")
        );

    // The closed parse contract the type implements, matched by name: the
    // generator targets netstandard2.0, where the interfaces are absent, and
    // a name is the only match available.
    private static Type? FindParsableContract(Type type, string contractName)
    {
        foreach (var contract in type.GetInterfaces())
        {
            if (
                contract.IsGenericType
                && string.Equals(
                    contract.GetGenericTypeDefinition().FullName,
                    contractName,
                    StringComparison.Ordinal
                )
            )
            {
                return contract;
            }
        }

        return null;
    }

    // A diagnostic naming a huge value stays readable: the text is cut at a
    // length the build output can carry.
    private const int DiagnosticTextLimit = 120;

    private static string TruncateForDiagnostic(string text) =>
        text.Length <= DiagnosticTextLimit ? text : text.Substring(0, DiagnosticTextLimit) + "...";
}
