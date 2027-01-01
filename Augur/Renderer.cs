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
    string InaccessibleSymbol,
    string ContainerNamespace,
    string ContainerFullyQualifiedName,
    string ContainerModifiers,
    EquatableArray<ContainerLevel> Chain,
    bool InstanceConstructible,
    bool UsesUtf8Contract,
    bool UsesTryParseShape
);

/// <summary>
/// One level of a receiver's containing-type chain, outermost first. The
/// generator emits a partial part for every level, so each level's kind and
/// its `partial` declaration are data the emitter needs, not something it can
/// re-derive at render time.
/// </summary>
/// <param name="Name">The type's name as declared.</param>
/// <param name="Kind">The kind keyword: class, struct, record class or record struct.</param>
/// <param name="IsPartial">Whether the user's declaration carries the partial modifier.</param>
internal readonly record struct ContainerLevel(string Name, string Kind, bool IsPartial);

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
    public static string Render(
        Target target,
        ImmutableArray<ComputedValue> values,
        ImmutableArray<string> carriedHelpers
    )
    {
        var builder = new StringBuilder();
        builder.RenderInterceptorFile(target, values, carriedHelpers);
        return builder.ToString();
    }

    public static string Render(RewritePlan plan, ImmutableArray<string> carriedHelpers)
    {
        var builder = new StringBuilder();
        builder.RenderRewriteFile(plan, carriedHelpers);
        return builder.ToString();
    }

    [Cutout.FileTemplate]
    private static partial void RenderInterceptorFile(
        this StringBuilder builder,
        Target target,
        ImmutableArray<ComputedValue> values,
        ImmutableArray<string> carriedHelpers
    );

    [Cutout.FileTemplate]
    private static partial void RenderRewriteFile(
        this StringBuilder builder,
        RewritePlan plan,
        ImmutableArray<string> carriedHelpers
    );

    // The parse shapes name helpers the receiver's own part carries, and
    // exactly one file per receiver declares each of them: two targets on one
    // receiver would each declare the member into the same partial part, and
    // the duplicate would not merge. The carrier is decided once, over every
    // target and every helper, before the file is rendered.
    public static void RenderParseHelpers(
        StringBuilder builder,
        Target target,
        ImmutableArray<string> carriedHelpers
    )
    {
        var indent = MemberIndent(target);
        foreach (var name in carriedHelpers)
        {
            builder.AppendLine();
            RenderHelper(builder, indent, name);
        }
    }

    // The rewrite file carries the helpers its unrolled literals name, under
    // the same exactly-one-carrier rule as the interceptor files.
    public static void RenderRewriteHelpers(
        StringBuilder builder,
        RewritePlan plan,
        ImmutableArray<string> carriedHelpers
    )
    {
        var indent = MemberIndent(plan.ContainerNamespace, plan.Chain);
        foreach (var name in carriedHelpers)
        {
            builder.AppendLine();
            RenderHelper(builder, indent, name);
        }
    }

    // The byte-form helper: a static abstract interface member can only be
    // accessed on a type parameter (CS8926), so a value whose only parse path
    // is the contract's UTF-8 bytes - Rune - has no literal the receiver could
    // name without one. The TryParse-form helpers are the opposite: a duck
    // type's TryParse is an ordinary public static member, so each helper is
    // a plain per-type method calling it, described by the serializer that
    // rendered the literal naming it.
    private static void RenderHelper(StringBuilder builder, string indent, string name)
    {
        if (string.Equals(name, Serializer.Utf8HelperName, StringComparison.Ordinal))
        {
            builder
                .Append(indent)
                .Append("private static TRune ")
                .Append(Serializer.Utf8HelperName)
                .AppendLine("<TRune>(string text)")
                .Append(indent)
                .AppendLine("    where TRune : global::System.IUtf8SpanParsable<TRune>")
                .Append(indent)
                .AppendLine(
                    "    => TRune.Parse(global::System.Text.Encoding.UTF8.GetBytes(text), null);"
                );
            return;
        }

        var helper =
            Serializer.DescribeHelper(name)
            ?? throw new InvalidOperationException(
                "the literal names the parse helper '"
                    + name
                    + "', which no rendered value described"
            );

        var call = helper.WithProvider
            ? helper.TypeDisplay + ".TryParse(text, null, out var parsed)"
            : helper.TypeDisplay + ".TryParse(text, out var parsed)";

        builder
            .Append(indent)
            .Append("private static ")
            .Append(helper.TypeDisplay)
            .Append(' ')
            .Append(name)
            .AppendLine("(string text)")
            .Append(indent)
            .AppendLine("    => " + call)
            .Append(indent)
            .AppendLine("        ? parsed")
            .Append(indent)
            .AppendLine(
                "        : throw new global::System.FormatException("
                    + "\"Augur could not rebuild '"
                    + helper.TypeDisplay
                    + "' from its frozen text\""
                    + ");"
            );
    }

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

    // The generated fields and tables live inside the receiver's own partial
    // type, so two targets on one receiver would collide on a shared
    // _compileTime_0. The discriminator is the method name plus each parameter's
    // simple type: two targets in one receiver always differ by name or by
    // parameters, so the prefix is unique within the type.
    public static string FieldPrefix(Target target)
    {
        var builder = new StringBuilder(SafeName(target.MethodName));
        foreach (var parameter in target.Parameters)
        {
            builder.Append('_').Append(SafeName(SimpleTypeName(parameter.TypeDisplay)));
        }

        return builder.ToString();
    }

    // A static target's interceptor is static. An instance target's interceptor
    // must carry a matching 'this' parameter (CS9148), so it drops the modifier
    // and becomes an instance method of the receiver's partial part.
    public static string InterceptorModifiers(Target target) =>
        target.IsStatic ? "static " : string.Empty;

    private static string SimpleTypeName(string display)
    {
        var dot = display.LastIndexOf('.');
        return dot >= 0 && dot < display.Length - 1 ? display.Substring(dot + 1) : display;
    }

    // The indentation every generated member sits at: one level for the
    // namespace block plus one level per containing-type declaration. A global
    // namespace receiver is refused, so the namespace level is present in
    // practice; the guard keeps the arithmetic honest for the shape anyway.
    public static string MemberIndent(Target target) =>
        MemberIndent(target.ContainerNamespace, target.Chain);

    public static string MemberIndent(string containerNamespace, EquatableArray<ContainerLevel> chain) =>
        new string(' ', ((containerNamespace.Length > 0 ? 1 : 0) + chain.Count) * 4);

    public static string MemberIndentOf(RewritePlan plan) =>
        MemberIndent(plan.ContainerNamespace, plan.Chain);

    // Opens the container the interceptor is emitted into: the namespace block,
    // a bare partial part for every outer level, and the target's own type with
    // its modifiers and kind. Outer parts omit accessibility and static — the
    // user's declaration carries them, and a part that omits them merges — but
    // the kind must match, or the compiler reports CS0261.
    public static void ContainerHeader(StringBuilder builder, Target target) =>
        ContainerHeaderParts(
            builder,
            target.ContainerNamespace,
            target.Chain,
            target.ContainerModifiers
        );

    public static void ContainerHeaderParts(
        StringBuilder builder,
        string containerNamespace,
        EquatableArray<ContainerLevel> chain,
        string containerModifiers
    )
    {
        var indent = 0;
        if (containerNamespace.Length > 0)
        {
            builder.Append("namespace ").AppendLine(containerNamespace);
            builder.AppendLine("{");
            indent = 1;
        }

        for (var level = 0; level < chain.Count; level++)
        {
            var declaration = chain[level];
            builder.Append(new string(' ', indent * 4));
            if (level == chain.Count - 1)
            {
                builder.Append(containerModifiers);
                if (containerModifiers.Length > 0)
                {
                    builder.Append(' ');
                }
            }

            builder
                .Append("partial ")
                .Append(declaration.Kind)
                .Append(' ')
                .AppendLine(declaration.Name);
            builder.Append(new string(' ', indent * 4));
            if (level == chain.Count - 1)
            {
                // The first member emits the newline after the opening brace,
                // so adding one here would leave a blank line inside the type.
                builder.Append("{");
            }
            else
            {
                builder.AppendLine("{");
            }

            indent++;
        }
    }

    // Closes every brace ContainerHeader opened, innermost first.
    public static void ContainerFooter(StringBuilder builder, Target target) =>
        ContainerFooterParts(builder, target.ContainerNamespace, target.Chain);

    public static void ContainerFooterParts(
        StringBuilder builder,
        string containerNamespace,
        EquatableArray<ContainerLevel> chain
    )
    {
        var depth = chain.Count + (containerNamespace.Length > 0 ? 1 : 0);
        for (var level = depth - 1; level >= 0; level--)
        {
            builder.Append(new string(' ', level * 4)).AppendLine("}");
        }
    }

    // The template-bound shapes: a call probe binds direct references, so the
    // rewrite template passes the plan and these open and close its container.
    public static void ContainerHeaderOf(StringBuilder builder, RewritePlan plan) =>
        ContainerHeaderParts(
            builder,
            plan.ContainerNamespace,
            plan.Chain,
            plan.ContainerModifiers
        );

    public static void ContainerFooterOf(StringBuilder builder, RewritePlan plan) =>
        ContainerFooterParts(builder, plan.ContainerNamespace, plan.Chain);

}
