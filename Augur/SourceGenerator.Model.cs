using System.Collections.Immutable;
using System.Globalization;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Augur;

/// <summary>
/// The target side of the pipeline: a decorated declaration is read into a
/// validated Target, its container chain, its surface and the names the
/// wrapper has to write.
/// </summary>
public sealed partial class SourceGenerator
{
    private static Target? ToTarget(GeneratorAttributeSyntaxContext context)
    {
        var method = (MethodDeclarationSyntax)context.TargetNode;
        var symbol = context.TargetSymbol as IMethodSymbol;
        if (symbol is null)
        {
            return null;
        }

        // The driver matched the attribute semantically, so the syntax it found
        // is already on the context. Searching the written name instead would
        // miss [global::Augur.CompileTime(...)] or an imported alias, and the
        // method would then be treated as having no domain.
        var attributeSyntax = FindCompileTimeAttribute(
            method.AttributeLists.SelectMany(attributeList => attributeList.Attributes),
            context.SemanticModel
        );

        var domain = ReadDomain(attributeSyntax, context.SemanticModel);
        var surface = SurfaceFor(symbol.ReturnType);

        var containingType = symbol.ContainingType;
        var fullyQualifiedType = containingType.ToDisplayString(
            SymbolDisplayFormat.FullyQualifiedFormat
        );
        var accessibility = TargetAccessibility(symbol, method);
        var containerNamespace = containingType.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : containingType.ContainingNamespace.ToDisplayString();

        var parameterSyntax = method.ParameterList.Parameters;
        var parameters = new List<ParameterInfo>(symbol.Parameters.Length);
        var (parameterTypeMin, parameterTypeMax) =
            symbol.Parameters.Length > 0
                ? ParameterRange(symbol.Parameters[0].Type)
                : (long.MinValue, long.MaxValue);
        for (var i = 0; i < symbol.Parameters.Length; i++)
        {
            var parameter = symbol.Parameters[i];
            var refKeyword = parameter.RefKind switch
            {
                RefKind.Ref => "ref",
                RefKind.Out => "out",
                RefKind.In => "in",
                _ => string.Empty,
            };

            var syntaxParameter = i < parameterSyntax.Count ? parameterSyntax[i] : null;
            var defaultValue =
                syntaxParameter is not null && syntaxParameter.Default is not null
                    ? syntaxParameter.Default.Value.ToString()
                    : string.Empty;

            parameters.Add(
                new ParameterInfo(
                    parameter.Name,
                    parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    refKeyword,
                    defaultValue
                )
            );
        }

        return new Target(
            MethodKey(symbol),
            fullyQualifiedType + "." + symbol.Name,
            symbol.Name,
            containingType.Name,
            symbol.IsStatic,
            symbol.TypeParameters.Length > 0,
            method.Modifiers.Any(static modifier => modifier.IsKind(SyntaxKind.AsyncKeyword)),
            symbol.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            surface,
            parameters.ToImmutableArray(),
            method.SyntaxTree,
            attributeSyntax is not null ? (SyntaxNode)attributeSyntax : method,
            method.Span,
            domain.HasDomain,
            domain.Min,
            domain.Max,
            domain.Text,
            domain.IsValid,
            parameterTypeMin,
            parameterTypeMax,
            accessibility.IsAccessible,
            accessibility.InaccessibleSymbol,
            containerNamespace,
            fullyQualifiedType,
            ContainerModifiersOf(method),
            ContainerChain(method),
            InstanceConstructible(symbol, containingType),
            UsesUtf8Contract(symbol.ReturnType),
            UsesTryParseShape(symbol.ReturnType)
        );
    }

    // The byte form is the literal for a return type whose only parse path
    // is the contract's UTF-8 bytes: it implements IUtf8SpanParsable<TSelf>
    // and carries no static Parse(string) the string form could name. The
    // flag rides on the target so the emitter knows which receiver's file
    // carries the generated helper.
    private static bool UsesUtf8Contract(ITypeSymbol returnType)
    {
        return (
                returnType.AllInterfaces.Any(static iface =>
                    iface is INamedTypeSymbol named
                    && string.Equals(
                        DefinitionName(named),
                        "System.IUtf8SpanParsable`1",
                        StringComparison.Ordinal
                    )
                )
            ) && !HasStaticParseString(returnType);
    }

    // The TryParse form of the well-known duck-typed shape: the declared
    // return type carries a static TryParse in one of the two well-known
    // forms and no static Parse(string), so its literals name the per-type
    // helper the receiver's part carries. Generic types are left out for the
    // same reason the serializer leaves them out: the helper literal names the
    // type in full, and two instantiations of one open generic would collide
    // on one helper name.
    private static bool UsesTryParseShape(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol { IsGenericType: true })
        {
            return false;
        }

        return HasTryParseCandidate(returnType) && !HasStaticParseString(returnType);
    }

    // The serializer's TryParse matcher on the semantic side: a static bool
    // TryParse whose parameters are (string) or (string, IFormatProvider)
    // followed by an out parameter of the type itself. The out-parameter check
    // is what excludes a generic TryParse<T>: its out parameter is the type
    // parameter, never the closed type.
    private static bool HasTryParseCandidate(ITypeSymbol type)
    {
        foreach (var member in type.GetMembers("TryParse"))
        {
            if (
                member is IMethodSymbol
                {
                    MethodKind: MethodKind.Ordinary,
                    IsStatic: true,
                    ReturnType: var returnType,
                    Parameters: var parameters
                }
            )
            {
                if (returnType.SpecialType != SpecialType.System_Boolean)
                {
                    continue;
                }

                if (parameters.Length is < 2 or > 3)
                {
                    continue;
                }

                if (parameters[0].Type.SpecialType != SpecialType.System_String)
                {
                    continue;
                }

                if (parameters.Length == 3 && !IsIFormatProvider(parameters[1].Type))
                {
                    continue;
                }

                var result = parameters[parameters.Length - 1];
                if (
                    result.RefKind == RefKind.Out
                    && SymbolEqualityComparer.Default.Equals(result.Type, type)
                )
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsIFormatProvider(ITypeSymbol type) =>
        type is INamedTypeSymbol named
        && string.Equals(DefinitionName(named), "System.IFormatProvider", StringComparison.Ordinal);

    // The serializer's Parse matcher on the semantic side: a static
    // Parse(string) whose return type is the type itself. A Parse that
    // rebuilds another type is not a shape member - the probe settled that
    // the literal it would render does not compile.
    private static bool HasStaticParseString(ITypeSymbol type)
    {
        foreach (var member in type.GetMembers("Parse"))
        {
            if (
                member
                    is IMethodSymbol
                    {
                        MethodKind: MethodKind.Ordinary,
                        IsStatic: true,
                        Parameters: var parameters,
                        ReturnType: var parseReturnType
                    }
                && parameters.Length == 1
                && parameters[0].Type.SpecialType == SpecialType.System_String
                && SymbolEqualityComparer.Default.Equals(parseReturnType, type)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static EquatableArray<ContainerLevel> ContainerChain(MethodDeclarationSyntax method) =>
        ContainerLevelsFrom(method.Parent);

    private static EquatableArray<ContainerLevel> ContainerChain(
        TypeDeclarationSyntax declaration
    ) => ContainerLevelsFrom(declaration);

    // The chain a generated wrapper nests into, outermost first, starting at
    // this node: every type declaration at or above it, so the wrapper can
    // reach the members the rewrite needs.
    private static EquatableArray<ContainerLevel> ContainerLevelsFrom(SyntaxNode? node)
    {
        var levels = new List<ContainerLevel>();
        for (
            var current = node;
            current is TypeDeclarationSyntax declaration;
            current = current.Parent
        )
        {
            levels.Insert(
                0,
                new ContainerLevel(
                    declaration.Identifier.ValueText,
                    KindOf(declaration),
                    declaration.Modifiers.Any(static modifier =>
                        modifier.IsKind(SyntaxKind.PartialKeyword)
                    )
                )
            );
        }

        return levels.ToImmutableArray();
    }

    private static string KindOf(TypeDeclarationSyntax declaration) =>
        declaration switch
        {
            RecordDeclarationSyntax record => record.ClassOrStructKeyword.IsKind(
                SyntaxKind.StructKeyword
            )
                ? "record struct"
                : "record class",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            _ => "class",
        };

    private static string ContainerModifiersOf(MethodDeclarationSyntax method)
    {
        var declaration = method.Parent as TypeDeclarationSyntax;
        if (declaration is null)
        {
            return string.Empty;
        }

        return string.Join(
            " ",
            declaration
                .Modifiers.Where(static modifier => !modifier.IsKind(SyntaxKind.PartialKeyword))
                .Select(static modifier => modifier.Text)
        );
    }

    private static bool InstanceConstructible(IMethodSymbol symbol, INamedTypeSymbol containingType)
    {
        if (symbol.IsStatic || containingType.IsValueType)
        {
            return true;
        }

        var constructors = containingType.InstanceConstructors;
        return constructors.IsEmpty
            || constructors.Any(constructor =>
                constructor.Parameters.IsEmpty
                && constructor.DeclaredAccessibility
                    is Accessibility.Public
                        or Accessibility.Internal
            );
    }

    private static FrozenSurface SurfaceFor(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol named)
        {
            return ContainerFamilies.SurfaceOf(DefinitionName(named)) ?? FrozenSurface.Runtime;
        }

        return FrozenSurface.Runtime;
    }

    private static string DefinitionName(INamedTypeSymbol named)
    {
        var display = named.OriginalDefinition.ToDisplayString(
            SymbolDisplayFormat.FullyQualifiedFormat
        );
        if (display.StartsWith("global::", StringComparison.Ordinal))
        {
            display = display.Substring("global::".Length);
        }

        var tick = display.IndexOf('<');
        return tick >= 0
            ? display.Substring(0, tick)
                + "`"
                + named.TypeArguments.Length.ToString(CultureInfo.InvariantCulture)
            : display;
    }

    private static string? FileScopedType(MethodDeclarationSyntax method)
    {
        for (var node = method.Parent; node is not null; node = node.Parent)
        {
            if (node is TypeDeclarationSyntax type && IsFileScoped(type.Modifiers))
            {
                return type.Identifier.ValueText;
            }

            if (node is EnumDeclarationSyntax member && IsFileScoped(member.Modifiers))
            {
                return member.Identifier.ValueText;
            }
        }

        return null;
    }

    private static bool IsFileScoped(SyntaxTokenList modifiers) =>
        modifiers.Any(static modifier => modifier.IsKind(SyntaxKind.FileKeyword));

    private static string QualifiedName(ISymbol symbol)
    {
        var parts = new List<string>();
        for (
            var current = symbol;
            current is not null && current.Kind != SymbolKind.Namespace;
            current = current.ContainingSymbol
        )
        {
            parts.Insert(0, current.Name);
        }

        return string.Join(".", parts);
    }

    private static string AccessibilityText(Accessibility accessibility) =>
        accessibility switch
        {
            Accessibility.Private => "private",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedAndInternal => "private protected",
            _ => accessibility.ToString().ToLowerInvariant(),
        };

    private static string MethodKey(IMethodSymbol method)
    {
        var signature = Concatenate(
            method.Parameters.Select(p =>
                p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            ),
            ", "
        );
        return method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            + "."
            + method.Name
            + "("
            + signature
            + ")";
    }

    private static (bool HasDomain, bool IsValid, int Min, int Max, string Text) ReadDomain(
        AttributeSyntax? attribute,
        SemanticModel semanticModel
    )
    {
        if (attribute is null || attribute.ArgumentList is null)
        {
            return (false, true, 0, 0, string.Empty);
        }

        var arguments = attribute.ArgumentList.Arguments;
        if (arguments.Count == 0)
        {
            return (false, true, 0, 0, string.Empty);
        }

        var text = "(" + Concatenate(arguments.Select(a => a.Expression.ToString()), ", ") + ")";
        var bounds = BindBounds(arguments, semanticModel);
        return bounds is null
            ? (true, false, 0, 0, text)
            : (true, true, bounds[0], bounds[1], text);
    }

    private static (long Min, long Max) ParameterRange(ITypeSymbol type)
    {
        if (type.SpecialType != SpecialType.None)
        {
            return type.SpecialType switch
            {
                SpecialType.System_SByte => (-128L, 127L),
                SpecialType.System_Byte => (0L, 255L),
                SpecialType.System_Int16 => (-32768L, 32767L),
                SpecialType.System_UInt16 => (0L, 65535L),
                SpecialType.System_Int32 => (int.MinValue, int.MaxValue),
                SpecialType.System_UInt32 => (0L, 4294967295L),
                SpecialType.System_Int64 => (long.MinValue, long.MaxValue),
                SpecialType.System_UInt64 => (0L, long.MaxValue),
                SpecialType.System_Char => (0L, 65535L),
                _ => (long.MinValue, long.MaxValue),
            };
        }

        return (long.MinValue, long.MaxValue);
    }

    private static (bool IsAccessible, string InaccessibleSymbol) TargetAccessibility(
        IMethodSymbol symbol,
        MethodDeclarationSyntax method
    )
    {
        // The execution wrapper names the method and its return type, and the host
        // project must compile the method to run it, so both must be reachable.
        // Parameter types drop out: the wrapper passes frozen literals and never
        // names a parameter type.
        var signature = new List<ISymbol> { symbol, symbol.ReturnType };

        foreach (var candidate in signature)
        {
            for (
                var current = candidate;
                current is not null && current.Kind != SymbolKind.Namespace;
                current = current.ContainingSymbol
            )
            {
                if (
                    current.DeclaredAccessibility
                    is Accessibility.Private
                        or Accessibility.Protected
                        or Accessibility.ProtectedAndInternal
                )
                {
                    return (
                        false,
                        $"'{QualifiedName(current)}' is {AccessibilityText(current.DeclaredAccessibility)}"
                    );
                }
            }
        }

        var fileScoped = FileScopedType(method);
        return fileScoped is null
            ? (true, string.Empty)
            : (false, $"'{fileScoped}' is file scoped");
    }
}
