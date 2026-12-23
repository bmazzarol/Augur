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
internal readonly record struct AugurTarget(
    string MethodKey,
    string FullyQualifiedName,
    string MethodName,
    string TypeName,
    bool IsStatic,
    bool IsGeneric,
    string ReturnTypeDisplay,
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
internal readonly record struct AugurInvocation(
    string MethodKey,
    EquatableArray<string> ArgumentExpressions,
    EquatableArray<string> InterceptsAttributes,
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
    EquatableArray<string> InterceptsAttributes,
    bool IsMutable,
    bool IsTable,
    EquatableArray<string> Entries
);

/// <summary>
/// Renders a [CompileTime] target and its computed values into a generated source
/// file: a cached field per unique argument set, plus the interceptor methods
/// that Roslyn wires to the call sites. Interceptors live in a dedicated
/// namespace because C# refuses interceptors declared in the global namespace.
/// The shape of the file is a Cutout template, rendered at compile time; the
/// parameter list is a nested Cutout template of its own, invoked with a
/// {% call %} statement, and the remaining string munging (safe names, index
/// expressions) stays in ordinary C# helpers that the template calls.
/// </summary>
internal static partial class AugurRenderer
{
    public static string Render(AugurTarget target, ImmutableArray<ComputedValue> values)
    {
        var builder = new StringBuilder();
        builder.RenderInterceptorFile(target, values);
        return builder.ToString();
    }

    [Cutout.FileTemplate]
    private static partial void RenderInterceptorFile(
        this StringBuilder builder,
        AugurTarget target,
        ImmutableArray<ComputedValue> values
    );

    private static string SwitchInput(AugurTarget target)
    {
        var parameter = target.Parameters[0];
        return parameter.TypeDisplay is "char" or "byte" or "sbyte" or "ushort" or "short"
            ? "(int)" + parameter.Name
            : parameter.Name;
    }

    [Cutout.Template(
        """
            {% for i = 0; i < parameters.Count; i++ %}
            {%- if i > 0 %}, {% end -%}
            {%- if parameters[i].RefKindKeyword.Length > 0 %}{{ parameters[i].RefKindKeyword }} {% end -%}
            {{ parameters[i].TypeDisplay }} {{ parameters[i].Name }}
            {%- if parameters[i].DefaultValue.Length > 0 %} = {{ parameters[i].DefaultValue }}{% end -%}
            {%- end -%}
            """
    )]
    private static partial void RenderParameters(
        this StringBuilder builder,
        EquatableArray<ParameterInfo> parameters
    );

    private static string FormatInvariant(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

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
