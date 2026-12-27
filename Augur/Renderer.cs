using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Augur;

/// <summary>
/// A [CompileTime] method as the generator sees it. Everything in this record is
/// plain immutable data so the incremental driver can cache it by value.
/// </summary>
internal readonly record struct Target(
    string MethodKey,
    string FullyQualifiedName,
    string MethodName,
    string TypeName,
    bool IsStatic,
    bool IsGeneric,
    bool IsAsync,
    string ReturnTypeDisplay,
    FrozenSurface Surface,
    EquatableArray<ParameterInfo> Parameters,
    SyntaxTree Tree,
    SyntaxNode AttributeNode,
    TextSpan MethodSpan,
    bool HasDomain,
    int DomainMin,
    int DomainMax,
    string DomainText,
    bool DomainBoundsAreReadable,
    long ParameterTypeMin,
    long ParameterTypeMax,
    bool IsAccessible,
    string InaccessibleSymbol
);

/// <summary>
/// One parameter of a [CompileTime] method, including its ref kind and default so
/// the interceptor signature matches the original exactly.
/// </summary>
internal readonly record struct ParameterInfo(
    string Name,
    string TypeDisplay,
    string RefKindKeyword,
    string DefaultValue
);

/// <summary>
/// A call site of a [CompileTime] method.
/// </summary>
internal readonly record struct Invocation(
    string MethodKey,
    EquatableArray<string> ArgumentExpressions,
    EquatableArray<string> InterceptsAttributes,
    SyntaxTree Tree,
    TextSpan Span,
    string? InvalidArgument,
    bool NotInterceptable
);

/// <summary>
/// The literal form a frozen collection takes, chosen by the declared return
/// type. A frozen list is written as a collection expression and the compiler
/// selects the type from the declared return type; a frozen dictionary is
/// written as an ImmutableDictionary literal. Either way a caller gets what
/// the declaration promises, whatever collection the method returned.
/// </summary>
internal enum FrozenSurface
{
    /// <summary>The declared type says nothing: serialize by the value's own type.</summary>
    Runtime,

    /// <summary>
    /// The declaration promises a frozen list - IReadOnlyList&lt;T&gt;,
    /// IReadOnlyCollection&lt;T&gt;, ImmutableArray&lt;T&gt;,
    /// ImmutableList&lt;T&gt; or ImmutableHashSet&lt;T&gt;: freeze as a
    /// collection expression the compiler types by the declaration.
    /// </summary>
    FrozenList,

    /// <summary>
    /// The declaration promises a frozen dictionary -
    /// IReadOnlyDictionary&lt;K, V&gt; or ImmutableDictionary&lt;K, V&gt;: freeze
    /// as an ImmutableDictionary literal.
    /// </summary>
    FrozenDictionary,
}

/// <summary>
/// The shape a frozen value takes in the generated file, which decides how the
/// interceptor returns it. A domain freezes a whole table; mutability decides
/// whether the value is one shared static field or a literal written at every
/// call site so each call gets its own instance.
/// </summary>
internal enum ValueShape
{
    /// <summary>An immutable value: one static field, returned as is.</summary>
    Plain,

    /// <summary>
    /// A value written as a literal at each call site, so each call gets its own
    /// instance. Mutable values need this to keep callers from corrupting each
    /// other; a read-only surface keeps it so a caller who casts cannot corrupt
    /// another caller's view.
    /// </summary>
    Mutable,

    /// <summary>An immutable domain: one static array, indexed with a bounds check.</summary>
    Table,

    /// <summary>A mutable domain: a switch over the entries, fresh per call.</summary>
    MutableTable,
}

/// <summary>
/// One executed call of a [CompileTime] method with its frozen, serialized result.
/// </summary>
internal readonly record struct ComputedValue(
    string Serialized,
    EquatableArray<string> InterceptsAttributes,
    ValueShape Shape,
    EquatableArray<string> Entries
);

/// <summary>
/// A frozen value as it will be written: the literal, the per-domain entries
/// (empty for a single value), and the type the call returned.
/// </summary>
internal readonly record struct FrozenResult(
    string Text,
    ImmutableArray<string> Entries,
    Type? FrozenType
);

/// <summary>
/// One unique argument set of a target's call sites: the argument expressions
/// the wrapper evaluates, and every invocation bound to them.
/// </summary>
internal readonly record struct ArgumentGroup(
    string Key,
    Invocation First,
    ImmutableArray<Invocation> Invocations
);

/// <summary>
/// Renders a [CompileTime] target and its computed values into a generated source
/// file: a cached field per unique argument set, plus the interceptor methods
/// that Roslyn wires to the call sites. Interceptors live in a dedicated
/// namespace because C# refuses interceptors declared in the global namespace.
/// The shape of the file is a Cutout template, rendered at compile time; the
/// string munging (safe names, parameter lists, index expressions) stays in
/// ordinary C# helpers that the template calls with {% call %}, each writing
/// straight into the builder instead of returning an intermediate string.
/// </summary>
internal static partial class Renderer
{
    public static string Render(Target target, ImmutableArray<ComputedValue> values)
    {
        var builder = new StringBuilder();
        builder.RenderInterceptorFile(target, values);
        return builder.ToString();
    }

    [Cutout.FileTemplate]
    private static partial void RenderInterceptorFile(
        this StringBuilder builder,
        Target target,
        ImmutableArray<ComputedValue> values
    );

    private static void SwitchInput(StringBuilder builder, Target target)
    {
        var parameter = target.Parameters[0];
        if (parameter.TypeDisplay is "char" or "byte" or "sbyte" or "ushort" or "short")
        {
            builder.Append("(int)").Append(parameter.Name);
        }
        else
        {
            builder.Append(parameter.Name);
        }
    }

    private static void RenderParameters(
        StringBuilder builder,
        EquatableArray<ParameterInfo> parameters
    )
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (i > 0)
            {
                builder.Append(", ");
            }

            if (parameter.RefKindKeyword.Length > 0)
            {
                builder.Append(parameter.RefKindKeyword).Append(' ');
            }

            builder.Append(parameter.TypeDisplay).Append(' ').Append(parameter.Name);

            if (parameter.DefaultValue.Length > 0)
            {
                builder.Append(" = ").Append(parameter.DefaultValue);
            }
        }
    }

    private static string FormatInvariant(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static void IndexExpression(StringBuilder builder, Target target)
    {
        var parameter = target.Parameters[0];
        if (
            string.Equals(parameter.TypeDisplay, "int", StringComparison.Ordinal)
            && target.DomainMin == 0
        )
        {
            builder.Append(parameter.Name);
            return;
        }

        builder
            .Append("(int)(")
            .Append(parameter.Name)
            .Append(DomainOffset(target.DomainMin))
            .Append(')');
    }

    private static string DomainOffset(int domainMin)
    {
        if (domainMin == 0)
        {
            return string.Empty;
        }

        long magnitude = domainMin < 0 ? -(long)domainMin : domainMin;
        return domainMin < 0
            ? " + " + magnitude.ToString(CultureInfo.InvariantCulture)
            : " - " + magnitude.ToString(CultureInfo.InvariantCulture);
    }

    public static void SafeName(StringBuilder builder, string name)
    {
        var start = builder.Length;
        for (var i = 0; i < name.Length; i++)
        {
            var character = name[i];
            if (char.IsLetterOrDigit(character) || character == '_')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append('_');
            }
        }

        if (builder.Length == start || char.IsDigit(builder[start]))
        {
            builder.Insert(start, '_');
        }
    }

    public static string SafeName(string name)
    {
        var builder = new StringBuilder(name.Length);
        SafeName(builder, name);
        return builder.ToString();
    }
}
