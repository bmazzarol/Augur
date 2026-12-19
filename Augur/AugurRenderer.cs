using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Augur;

/// <summary>
/// A [CompileTime] method as the generator sees it. Everything in this record is
/// plain immutable data so the incremental driver can cache it by value.
/// </summary>
internal readonly record struct AugurTarget(
    string MethodKey,
    string FullyQualifiedName,
    string MethodName,
    string TypeName,
    bool IsStatic,
    bool IsGeneric,
    string ReturnTypeDisplay,
    ImmutableArray<ParameterInfo> Parameters,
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
    ImmutableArray<string> SideEffects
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
internal readonly record struct AugurInvocation(
    string MethodKey,
    ImmutableArray<string> ArgumentExpressions,
    ImmutableArray<string> InterceptsAttributes,
    SyntaxTree Tree,
    TextSpan Span,
    string? InvalidArgument,
    bool NotInterceptable
);

/// <summary>
/// One executed call of a [CompileTime] method with its frozen, serialized result.
/// </summary>
internal readonly record struct ComputedValue(
    string Serialized,
    ImmutableArray<string> InterceptsAttributes,
    bool IsMutable,
    bool IsTable,
    ImmutableArray<string> Entries
);

/// <summary>
/// Renders a [CompileTime] target and its computed values into a generated source
/// file: a cached field per unique argument set, plus the interceptor methods
/// that Roslyn wires to the call sites. Interceptors live in a dedicated
/// namespace because C# refuses interceptors declared in the global namespace.
/// The shape of the file is a Cutout template, rendered at compile time; the
/// string munging (safe names, parameter lists, index expressions) stays in
/// ordinary C# helpers that the template calls.
/// </summary>
internal static partial class AugurRenderer
{
    public static string Render(AugurTarget target, ImmutableArray<ComputedValue> values)
    {
        var builder = new StringBuilder();
        builder.RenderInterceptorFile(target, values);
        return builder.ToString();
    }

    // The template lives in InterceptorFile.cs.liquid, wired to this method by the
    // template_method option in .editorconfig and read at compile time as an
    // additional file. Cutout whitespace control lands every branch exactly on
    // the generated line structure: a `{%-` tag swallows the whitespace before
    // it, a plain tag contributes its own line's newline, and a `-%}` would also
    // swallow the next line's indentation, so none are used. Branches therefore
    // open with the newline of their opening tag and close on the method's
    // closing brace; the loop tags then supply the blank lines that separate one
    // interceptor from the next.
    [Cutout.FileTemplate]
    private static partial void RenderInterceptorFile(
        this StringBuilder builder,
        AugurTarget target,
        ImmutableArray<ComputedValue> values
    );

    // A narrow parameter type is widened before the switch. A byte domain
    // that covers every byte leaves the fallback arm unreachable, and a char
    // domain cannot match integer arms. Switching on int keeps both shapes
    // legal, and the fallback stays reachable.
    private static string SwitchInput(AugurTarget target)
    {
        var parameter = target.Parameters[0];
        return parameter.TypeDisplay is "char" or "byte" or "sbyte" or "ushort" or "short"
            ? "(int)" + parameter.Name
            : parameter.Name;
    }

    private static string RenderParameters(ImmutableArray<ParameterInfo> parameters)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < parameters.Length; i++)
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

        return builder.ToString();
    }

    // Numbers in the generated file are formatted invariantly. StringBuilder's
    // numeric overloads follow the current culture, and under cultures such as
    // fa-IR or ar-EG a negative bound renders with a non-ASCII minus sign and
    // invisible bidi marks, which the consumer's compiler cannot read. The
    // template calls this for every number it writes.
    private static string FormatInvariant(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    // A domain table is indexed by the parameter. Only an `int` parameter with
    // a zero lower bound indexes directly; anything else is shifted and cast.
    private static string IndexExpression(AugurTarget target)
    {
        var parameter = target.Parameters[0];
        if (
            string.Equals(parameter.TypeDisplay, "int", StringComparison.Ordinal)
            && target.DomainMin == 0
        )
        {
            return parameter.Name;
        }

        return "(int)(" + parameter.Name + DomainOffset(target.DomainMin) + ")";
    }

    // A domain with a negative lower bound is shifted by addition, so the
    // generated index never reads as "n - -3". The magnitude is taken in long:
    // Math.Abs(int.MinValue) overflows, and a domain may start at int.MinValue.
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

    public static string SafeName(string name)
    {
        var builder = new StringBuilder(name.Length);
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

        if (builder.Length == 0 || char.IsDigit(builder[0]))
        {
            builder.Insert(0, '_');
        }

        return builder.ToString();
    }
}
