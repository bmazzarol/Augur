using System.Collections.Immutable;
using System.Globalization;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Augur;

/// <summary>
/// Finding the CompileTime attribute, in syntax and in symbols, and whether the compilation can intercept at all.
/// </summary>
public sealed partial class AugurSourceGenerator
{
    /// <summary>
    /// Matches the attribute as written in source: `CompileTime`,
    /// `CompileTimeAttribute` or the fully qualified name.
    /// </summary>
    /// <param name="name">The attribute name as the developer wrote it.</param>
    private static bool IsCompileTimeAttribute(string name)
    {
        return name.Equals("CompileTime", StringComparison.Ordinal)
            || name.Equals(AttributeName, StringComparison.Ordinal)
            || name.Equals(AttributeFullName, StringComparison.Ordinal);
    }

    private static AttributeSyntax? FindCompileTimeAttribute(
        IEnumerable<AttributeSyntax> attributes,
        SemanticModel semanticModel
    )
    {
        foreach (var attribute in attributes)
        {
            var symbol = semanticModel.GetSymbolInfo(attribute).Symbol;
            var attributeType = symbol is IMethodSymbol method
                ? (ISymbol?)method.ContainingType
                : symbol as ITypeSymbol;
            if (attributeType is ITypeSymbol type)
            {
                if (IsCompileTimeAttributeType(type))
                {
                    return attribute;
                }

                // Resolved to another type: the written name means nothing. A
                // foreign CompileTimeAttribute is not Augur's, and matching it
                // by name would report AUGUR021 for someone else's attribute.
                continue;
            }

            // The semantic model can still be unresolved while the generator
            // runs on a broken compilation, so fall back to the written name -
            // but only for an attribute that did not resolve to a different
            // type.
            if (IsCompileTimeAttribute(attribute.Name.ToString()))
            {
                return attribute;
            }
        }

        return null;
    }

    private static bool IsCompileTimeAttributeType(ITypeSymbol type)
    {
        return string.Equals(type.Name, AttributeName, StringComparison.Ordinal)
            && string.Equals(
                type.ContainingNamespace?.ToDisplayString(),
                AttributeNamespace,
                StringComparison.Ordinal
            );
    }

    private static bool HasCompileTimeAttribute(IMethodSymbol method)
    {
        return method
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass is not null
                && string.Equals(
                    attribute.AttributeClass.Name,
                    AttributeName,
                    StringComparison.Ordinal
                )
                && string.Equals(
                    attribute.AttributeClass.ContainingNamespace?.ToDisplayString(),
                    AttributeNamespace,
                    StringComparison.Ordinal
                )
            );
    }
}
