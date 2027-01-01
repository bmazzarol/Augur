using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur;

/// <summary>
/// The literal forms of a value that round-trips through a well-known parse
/// shape. The shape is a fixed, documented set of signatures, not an arbitrary
/// convention, and no interface is required to carry it: a static
/// Parse(string) that rebuilds the type, a static TryParse in either well-known
/// form, or the IUtf8SpanParsable&lt;TSelf&gt; byte contract. IParsable and
/// IUtf8SpanParsable are the contract instances of the family - #54 - and the
/// duck-typed forms are the well-known shape of #56: Version and a user struct
/// with a static Parse ride the same path without committing to a BCL
/// interface. The generator targets netstandard2.0, where none of these
/// interfaces exist, so every signature is matched by name and probed by
/// reflection, the same pattern the container families use.
///
/// The precedence a probe on the real compiler settled: Parse(string) &gt;
/// TryParse(string, IFormatProvider?, out T) &gt; TryParse(string, out T) &gt; the
/// UTF-8 byte contract. A type matching both an interface and a duck shape
/// (Guid, Version) takes the string-form signature, which renders exactly the
/// literal the contract path already wrote.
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

    // The prefix of the TryParse-form helpers: a duck type's TryParse is an
    // ordinary static member, so unlike the byte form these helpers are plain
    // per-type methods on the receiver's part, named after the type they
    // rebuild.
    internal const string DuckHelperPrefix = "AugurParse_";

    private static readonly ConcurrentDictionary<Type, MethodInfo?> StringParses = new();

    private static readonly ConcurrentDictionary<Type, MethodInfo?> Utf8Probes = new();

    // The TryParse forms of the well-known shape, matched once per type: the
    // IParsable form first, then the plain form, in the precedence the probe
    // settled.
    private static readonly ConcurrentDictionary<Type, MethodInfo?> TryParseProviders = new();

    private static readonly ConcurrentDictionary<Type, MethodInfo?> TryParseStrings = new();

    // The shape each rendered TryParse-form helper carries, so the emitter can
    // write the helper's body from the name the literal used. Populated as the
    // literal is rendered; deterministic per type, so the registry survives
    // incremental passes unchanged.
    private static readonly ConcurrentDictionary<string, ParseHelper> ParseHelpers = new(
        StringComparer.Ordinal
    );

    /// <summary>
    /// One TryParse-form helper the generated code must carry: the type the
    /// helper rebuilds, written the way every other literal writes it, and
    /// whether the probe called the IParsable form with a format provider.
    /// </summary>
    /// <param name="TypeDisplay">The type's literal name.</param>
    /// <param name="WithProvider">
    /// True when the helper calls TryParse(string, IFormatProvider?, out T),
    /// false when it calls TryParse(string, out T).
    /// </param>
    internal sealed record ParseHelper(string TypeDisplay, bool WithProvider);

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
    /// the well-known parse shape: a static Parse(string) that rebuilds the
    /// type, a static TryParse in either well-known form, or the UTF-8 byte
    /// contract. No interface is required - Version and a user struct ride the
    /// duck-typed path - and an IParsable type with no static Parse(string)
    /// freezes through its TryParse form instead of falling back to its state.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True when <see cref="RenderParsable" /> can handle the type.</returns>
    internal static bool HasParseLiteralForm(Type type)
    {
        if (StringParse(type) is not null || TryParseShape(type) is not null)
        {
            return true;
        }

        // The byte form is #54's contract instance: the one path a string
        // signature cannot carry.
        return FindParsableContract(type, Utf8SpanParsableContract) is not null;
    }

    /// <summary>
    /// Renders a value of the parse shape as its parse literal, or false when
    /// the type carries no shape member. Every value is probed first: the
    /// literal is only as good as the round-trip it reproduces, and a value
    /// that does not round-trip - or a shape whose candidates disagree about
    /// it - is refused instead of mis-rendered.
    /// </summary>
    /// <param name="builder">The literal builder to write into.</param>
    /// <param name="value">The frozen value.</param>
    /// <param name="type">The runtime type of the value.</param>
    /// <returns>True when the type carries a shape member.</returns>
    internal static bool RenderParsable(StringBuilder builder, object value, Type type)
    {
        if (!HasParseLiteralForm(type))
        {
            return false;
        }

        if (StringParse(type) is { } stringParse)
        {
            var text = RoundTripText(value, type);
            if (RoundTripsThroughParse(stringParse, value, text))
            {
                RenderStringForm(builder, type, text);
                return true;
            }

            throw new NotSupportedException(ShapeFailureMessage(type, value, text));
        }

        if (TryParseShape(type) is { } shape)
        {
            var text = RoundTripText(value, type);
            if (TryParseRoundTrips(shape, value, text))
            {
                RenderTryParseForm(builder, type, text, shape);
                return true;
            }

            throw new NotSupportedException(ShapeFailureMessage(type, value, text));
        }

        RenderUtf8Form(builder, value, type);
        return true;
    }

    // The string form: the consumer parses the value's own text back, so the
    // literal is exactly the probe's input - and the probe is exactly the
    // literal's semantics.
    private static void RenderStringForm(StringBuilder builder, Type type, string text)
    {
        builder
            .Append(TypeName(type))
            .Append(".Parse(")
            .Append(SyntaxFactory.Literal(text).ToString())
            .Append(')');
    }

    // The TryParse form: the value's text is rebuilt by the type's own
    // TryParse, which the generated helper calls on the receiver's part - a
    // duck type's TryParse is an ordinary static member, so the helper is a
    // plain per-type method the receiver carries, exactly like the byte-form
    // helper Rune needs.
    private static void RenderTryParseForm(
        StringBuilder builder,
        Type type,
        string text,
        ParseShape shape
    )
    {
        var name = DuckHelperName(type);
        ParseHelpers[name] = new ParseHelper(TypeName(type), shape.WithProvider);
        builder.Append(name).Append('(').Append(SyntaxFactory.Literal(text).ToString()).Append(')');
    }

    /// <summary>
    /// The helper the receiver's generated part carries for a TryParse-form
    /// type, by the name the literal used.
    /// </summary>
    /// <param name="name">The helper name.</param>
    /// <returns>The helper's shape, or null when no value ever used it.</returns>
    internal static ParseHelper? DescribeHelper(string name) =>
        ParseHelpers.TryGetValue(name, out var helper) ? helper : null;

    // The TryParse form as the precedence the probe settled picks it: the
    // IParsable form when the type carries one, then the plain form. A generic
    // type is left out - the helper literal names the type in full, and two
    // instantiations of one open generic would collide on one helper name.
    private static ParseShape? TryParseShape(Type type)
    {
        if (type.IsGenericType)
        {
            return null;
        }

        if (TryParseProviderForm(type) is { } provider)
        {
            return new ParseShape(provider, WithProvider: true);
        }

        return TryParseStringForm(type) is { } plain ? new ParseShape(plain, false) : null;
    }

    // The shape a TryParse-form literal resolves to: the method to probe and
    // call, and whether it is the IParsable form that takes a format provider.
    private readonly record struct ParseShape(MethodInfo Method, bool WithProvider);

    // The IParsable form: static bool TryParse(string, IFormatProvider, out T),
    // matched by name once per type. The out parameter must be the type itself,
    // which also excludes a generic TryParse<T> - its out parameter is the type
    // parameter, never the closed type.
    private static MethodInfo? TryParseProviderForm(Type type) =>
        TryParseProviders.GetOrAdd(type, static candidate => FindTryParse(candidate, true));

    // The plain form: static bool TryParse(string, out T), matched once per
    // type under the same exclusions.
    private static MethodInfo? TryParseStringForm(Type type) =>
        TryParseStrings.GetOrAdd(type, static candidate => FindTryParse(candidate, false));

    private static MethodInfo? FindTryParse(Type type, bool withProvider)
    {
        foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
        {
            if (method.ReturnType != typeof(bool))
            {
                continue;
            }

            if (method.GetParameters() is not System.Reflection.ParameterInfo[] parameters)
            {
                continue;
            }

            if (parameters.Length != (withProvider ? 3 : 2))
            {
                continue;
            }

            if (parameters[0].ParameterType != typeof(string))
            {
                continue;
            }

            if (withProvider && parameters[1].ParameterType != typeof(IFormatProvider))
            {
                continue;
            }

            var result = parameters[parameters.Length - 1];
            if (result.ParameterType.IsByRef && result.ParameterType.GetElementType() == type)
            {
                return method;
            }
        }

        return null;
    }

    // The helper a TryParse-form type's literal names, from the type's
    // flattened full name: the emitter derives the same name from the
    // declaration's display form, so both sides must flatten identically.
    internal static string DuckHelperName(Type type) =>
        DuckHelperPrefix + Renderer.SafeName(FlattenFullName(type));

    // The semantic mirror of <see cref="DuckHelperName" />: the generator
    // names a declared shape from the type's display string, which already
    // uses '.' for nested types and '<' for type arguments where FullName
    // uses '+' and a tick marker.
    internal static string DuckHelperNameForDisplay(string display)
    {
        var name = display.StartsWith("global::", StringComparison.Ordinal)
            ? display.Substring("global::".Length)
            : display;

        var tick = name.IndexOf('<');
        return DuckHelperPrefix + Renderer.SafeName(tick >= 0 ? name.Substring(0, tick) : name);
    }

    // The Parse probe: the literal is only as good as the round-trip it
    // reproduces, so the parsed value must equal the frozen one.
    private static bool RoundTripsThroughParse(MethodInfo parse, object value, string text)
    {
        object? parsed;
        try
        {
            parsed = parse.Invoke(null, new object?[] { text });
        }
        catch (TargetInvocationException)
        {
            // A Parse that throws on the text is a value that does not
            // round-trip, not a failure the build should report twice.
            return false;
        }

        return Equals(parsed, value);
    }

    // The TryParse probe: the same equality rule as the Parse probe, on the
    // value the out parameter received.
    private static bool TryParseRoundTrips(ParseShape shape, object value, string text)
    {
        var arguments = shape.WithProvider
            ? new object?[] { text, null, value }
            : new object?[] { text, value };

        try
        {
            var roundTripped = (bool)shape.Method.Invoke(null, arguments)!;
            return roundTripped && Equals(arguments[arguments.Length - 1], value);
        }
        catch (TargetInvocationException)
        {
            return false;
        }
    }

    // The refusal a failing or ambiguous shape carries: every candidate the
    // type declares is named, with the ones that rebuild the value marked, so
    // the build output points at the disagreement instead of guessing.
    private static string ShapeFailureMessage(Type type, object value, string text)
    {
        var candidates = new List<string>();
        var rebuilt = new List<string>();

        if (StringParse(type) is { } parse && RoundTripsThroughParse(parse, value, text))
        {
            rebuilt.Add("Parse(string)");
        }
        else if (StringParse(type) is not null)
        {
            candidates.Add("Parse(string)");
        }

        if (TryParseProviderForm(type) is { } provider)
        {
            var shape = new ParseShape(provider, WithProvider: true);
            if (TryParseRoundTrips(shape, value, text))
            {
                rebuilt.Add("TryParse(string, IFormatProvider?, out T)");
            }
            else
            {
                candidates.Add("TryParse(string, IFormatProvider?, out T)");
            }
        }

        if (TryParseStringForm(type) is { } plain)
        {
            var shape = new ParseShape(plain, WithProvider: false);
            if (TryParseRoundTrips(shape, value, text))
            {
                rebuilt.Add("TryParse(string, out T)");
            }
            else
            {
                candidates.Add("TryParse(string, out T)");
            }
        }

        var headline =
            "the value '" + TruncateForDiagnostic(text) + "' of type '" + TypeName(type) + "' ";

        if (rebuilt.Count > 0)
        {
            // The winner the precedence picked fails while another candidate
            // rebuilds the value: the shape is ambiguous, and picking one side
            // silently would hide the disagreement.
            return (
                headline
                + "is ambiguous across its round-trip shapes: "
                + string.Join(", ", candidates)
                + " does not rebuild it, but "
                + string.Join(", ", rebuilt)
                + " does"
            );
        }

        return headline + "does not round-trip through " + string.Join(", ", candidates);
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

    // The text the parse shapes read back: the invariant form when the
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
    // overloads every BCL parse type carries, and the return-type check drops
    // a Parse that rebuilds another type - the probe settled that such a
    // member is not a shape member, because the literal it would render does
    // not compile.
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
                    is { } parse
                && parse.ReturnType == candidate
                    ? parse
                    : null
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
