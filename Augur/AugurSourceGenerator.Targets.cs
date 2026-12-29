using System;
using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Augur;

/// <summary>
/// The target side of the pipeline: declarations, constants, domains and
/// call sites are read into validated targets here.
/// </summary>
public sealed partial class AugurSourceGenerator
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
            InstanceConstructible(symbol, containingType)
        );
    }

    // The containing-type chain, outermost first. The generator emits a partial
    // part for every level, so the chain is read from the declaration syntax:
    // each level's name, kind and `partial` modifier are what the emitter and
    // the refusals need.
    private static EquatableArray<ContainerLevel> ContainerChain(MethodDeclarationSyntax method)
    {
        var levels = new List<ContainerLevel>();
        for (
            var node = method.Parent;
            node is TypeDeclarationSyntax declaration;
            node = node.Parent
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

    // The receiver's modifiers as written, minus `partial`: the generated part
    // re-declares them so the parts agree, and adds `partial` itself.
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

    // The wrapper constructs an instance receiver in the compiler, so the
    // receiver needs a parameterless constructor the wrapper can call from
    // outside the type. A struct always has one; a class with no declared
    // constructor has an implicit one; otherwise a public or internal
    // parameterless constructor must be declared.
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

    // The literal form a frozen collection takes follows the declared return
    // type, not the value the body happened to build: a method declared to
    // return a read-only collection or a frozen collection type promises a
    // collection its caller cannot mutate, so Augur freezes it whatever
    // runtime collection the body returned. A frozen list is a collection
    // expression the compiler types by the declaration; a frozen dictionary is
    // an ImmutableDictionary literal. Any other declaration - including a
    // custom type that merely implements one of these interfaces - freezes by
    // the value's own type, as it always has.
    private static FrozenSurface SurfaceFor(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol named)
        {
            return ContainerFamilies.SurfaceOf(DefinitionName(named)) ?? FrozenSurface.Runtime;
        }

        return FrozenSurface.Runtime;
    }

    // The container table is keyed by generic definition full names with the
    // arity tick appended, so a symbol's fully qualified display name has to be
    // normalised into that shape before the table is asked.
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

    // The domain is the pair of bounds written on the attribute. Both bounds have
    // to be constant integral expressions: a literal, a const, or an expression
    // that folds to one. An attribute with no arguments has no domain, and an
    // attribute whose bounds Augur cannot read is reported as AUGUR011 rather than
    // quietly turning into a one value table.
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

    // Attribute arguments bind the way the compiler binds them: a named argument
    // fills the constructor parameter it names, and a positional one fills the
    // next parameter no name has claimed. [CompileTime(max: 3, min: 1)] and
    // [CompileTime(min: 1, 3)] both declare 1..3. Returns null when a bound is not
    // a constant, a name is not min or max, or a bound is missing.
    private static int[]? BindBounds(
        SeparatedSyntaxList<AttributeArgumentSyntax> arguments,
        SemanticModel semanticModel
    )
    {
        var bounds = new int[2];
        var claimed = new bool[2];

        // Constructor arguments first: positional ones fill the next free slot,
        // a name fills the slot it names.
        if (!arguments.All(argument => BindPositional(argument, semanticModel, bounds, claimed)))
        {
            return null;
        }

        // Then the property assignments, which override what the constructor set.
        // [CompileTime(0, 3, Max = 2)] declares 0..2, not a duplicate bound.
        if (!arguments.All(argument => BindNamed(argument, semanticModel, bounds, claimed)))
        {
            return null;
        }

        return claimed[0] && claimed[1] ? bounds : null;
    }

    // One constructor argument: a positional one fills the next free slot, a
    // named one fills the slot it names. A named argument is skipped here; the
    // property pass below owns those.
    private static bool BindPositional(
        AttributeArgumentSyntax argument,
        SemanticModel semanticModel,
        int[] bounds,
        bool[] claimed
    )
    {
        if (argument.NameEquals is not null)
        {
            return true;
        }

        if (!TryReadConstant(argument.Expression, semanticModel, out int value))
        {
            return false;
        }

        var name = argument.NameColon?.Name.ToString();
        var slot = name is null ? NextFreeSlot(claimed) : BoundSlot(name);
        if (slot < 0 || claimed[slot])
        {
            return false;
        }

        bounds[slot] = value;
        claimed[slot] = true;
        return true;
    }

    // One property assignment, which overrides what the constructor set. A
    // positional argument is skipped here; the constructor pass above owns those.
    private static bool BindNamed(
        AttributeArgumentSyntax argument,
        SemanticModel semanticModel,
        int[] bounds,
        bool[] claimed
    )
    {
        if (argument.NameEquals is null)
        {
            return true;
        }

        if (!TryReadConstant(argument.Expression, semanticModel, out int value))
        {
            return false;
        }

        var slot = BoundSlot(argument.NameEquals.Name.ToString());
        if (slot < 0)
        {
            return false;
        }

        bounds[slot] = value;
        claimed[slot] = true;
        return true;
    }

    private static int BoundSlot(string name)
    {
        if (string.Equals(name, "min", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return string.Equals(name, "max", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
    }

    private static int NextFreeSlot(bool[] claimed)
    {
        if (!claimed[0])
        {
            return 0;
        }

        return claimed[1] ? -1 : 1;
    }

    private static bool TryReadConstant(
        ExpressionSyntax expression,
        SemanticModel model,
        out int value
    )
    {
        var constant = model.GetConstantValue(expression);
        if (!constant.HasValue)
        {
            value = 0;
            return false;
        }

        // A folded constant is boxed in whatever type the expression has, and
        // Roslyn uses long for anything that does not fit in int.
        switch (constant.Value)
        {
            case int small:
                value = small;
                return true;
            case long wide when wide >= int.MinValue && wide <= int.MaxValue:
                value = (int)wide;
                return true;
            case short narrow:
                value = narrow;
                return true;
            case sbyte tiny:
                value = tiny;
                return true;
            case byte unsignedTiny:
                value = unsignedTiny;
                return true;
            case ushort unsignedNarrow:
                value = unsignedNarrow;
                return true;
            case uint unsignedWide when unsignedWide <= int.MaxValue:
                value = (int)unsignedWide;
                return true;
            case char character:
                value = character;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    // The bounds of a domain have to be representable by the parameter the table
    // is indexed with, otherwise the generated switch arms and bounds check are
    // not valid C#.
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

    private static Invocation? ToInvocation(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var method =
            context.SemanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
            as IMethodSymbol;
        if (method is null || !HasCompileTimeAttribute(method))
        {
            return null;
        }

        var (argumentExpressions, invalidArgument) = ReadArguments(
            invocation,
            context.SemanticModel,
            cancellationToken
        );
        var (intercepts, notInterceptable) = ReadIntercepts(
            invocation,
            context.SemanticModel,
            cancellationToken
        );

        return new Invocation(
            MethodKey(method),
            argumentExpressions,
            intercepts,
            invocation.SyntaxTree,
            invocation.Span,
            invalidArgument,
            notInterceptable
        );
    }

    // Every argument has to be a literal the wrapper can re-evaluate. A variable
    // or an expression that reads one is reported as AUGUR005.
    private static (
        ImmutableArray<string> ArgumentExpressions,
        string? InvalidArgument
    ) ReadArguments(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        var arguments = invocation.ArgumentList.Arguments;
        var invalidArgument = arguments
            .Select(argument =>
                FindVariableReference(argument.Expression, semanticModel, cancellationToken)
            )
            .FirstOrDefault(problem => problem is not null);

        if (invalidArgument is not null)
        {
            return (ImmutableArray<string>.Empty, invalidArgument);
        }

        // The name stays in the stored text: the wrapper replays it verbatim, so
        // a named call site must stay named, or M(b: 1, a: 2) would bind
        // positionally and freeze the wrong value.
        return (
            arguments
                .Select(argument =>
                    argument.NameColon is null
                        ? argument.Expression.ToString()
                        : argument.NameColon.Name + ": " + argument.Expression
                )
                .ToImmutableArray(),
            null
        );
    }

    // The intercepts attribute is the call site the compiler will route. When
    // interceptors are unavailable (LangVersion below 12) the invocation is
    // still recorded so the user learns why nothing was frozen.
    private static (ImmutableArray<string> Intercepts, bool NotInterceptable) ReadIntercepts(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var location = semanticModel.GetInterceptableLocation(invocation, cancellationToken);
            if (location is null)
            {
                return (ImmutableArray<string>.Empty, true);
            }

            // The attribute is fully qualified; the renderer emits a file-local
            // InterceptsLocationAttribute declaration that this name resolves to.
            return (ImmutableArray.Create(location.GetInterceptsLocationAttributeSyntax()), false);
        }
        catch (Exception)
        {
            return (ImmutableArray<string>.Empty, true);
        }
    }

    private static List<Invocation> InvocationsForTarget(
        ImmutableArray<Invocation?> invocations,
        Target target
    )
    {
        var matches = new List<Invocation>();
        foreach (var invocation in invocations)
        {
            if (
                invocation is Invocation value
                && string.Equals(value.MethodKey, target.MethodKey, StringComparison.Ordinal)
            )
            {
                matches.Add(value);
            }
        }

        return matches;
    }

    private static Result<Target> ValidateTarget(Target target)
    {
        var node = target.AttributeNode;
        var errors = new List<GenerationError>();

        if (target.IsGeneric)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.GenericMethodsNotSupported,
                    node,
                    target.MethodName
                )
            );
        }

        if (target.IsAsync)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.AsyncTargetNotSupported,
                    node,
                    target.MethodName
                )
            );
        }

        if (!target.IsAccessible)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.TargetNotAccessible,
                    node,
                    target.MethodName,
                    target.InaccessibleSymbol
                )
            );
        }

        if (target.ContainerNamespace.Length == 0)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ReceiverInGlobalNamespace,
                    node,
                    target.MethodName
                )
            );
        }

        if (target.Chain.Any(level => !level.IsPartial))
        {
            var nonPartial = target.Chain.First(level => !level.IsPartial);
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ContainingTypeNotPartial,
                    node,
                    target.MethodName,
                    nonPartial.Name
                )
            );
        }

        if (!target.IsStatic && !target.InstanceConstructible)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.InstanceTargetNotConstructible,
                    node,
                    target.MethodName,
                    target.TypeName
                )
            );
        }

        if (target.HasDomain)
        {
            var size = (long)target.DomainMax - target.DomainMin + 1;
            var domainIsUsable =
                target.DomainBoundsAreReadable
                && target.Parameters.Count == 1
                && target.Parameters[0].RefKindKeyword.Length == 0
                && target.Parameters[0].DefaultValue.Length == 0
                && IsIntegralDisplay(target.Parameters[0].TypeDisplay)
                && target.DomainMax >= target.DomainMin
                && target.DomainMin >= target.ParameterTypeMin
                && target.DomainMax <= target.ParameterTypeMax
                && size <= MaxDomainSize;

            if (!domainIsUsable)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.FrozenDomainInvalid,
                        node,
                        target.MethodName,
                        target.DomainText,
                        MaxDomainSize.ToString(CultureInfo.InvariantCulture)
                    )
                );
            }
        }

        return errors.Count == 0
            ? FirebreakPipeline.Ok(target)
            : FirebreakPipeline.Err<Target>(errors);
    }

    // The interceptor is a part of the receiver's own type, so it names nothing
    // from outside. The compile-time wrapper does: it runs the method from
    // namespace Augur.Internal.Execution, naming the method, its containing
    // types, and - for a domain - the return type its table is built over.
    // Parameter types are never named by the wrapper, so they are not checked.
    // A target the wrapper cannot name can never be frozen, so the generator
    // says so at the attribute instead of letting Roslyn fail inside the
    // generated code with CS0122.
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

    // A file scoped type is reported by Roslyn as internal, but it is visible only
    // inside the file that declares it, and the interceptor Augur generates is a
    // different file. The keyword survives only in the syntax tree.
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

    private static bool IsIntegralDisplay(string typeDisplay)
    {
        return typeDisplay
            is "int"
                or "long"
                or "short"
                or "byte"
                or "uint"
                or "ulong"
                or "ushort"
                or "sbyte"
                or "char";
    }

    private static ImmutableArray<Invocation> CollectInterceptableInvocations(
        SourceProductionContext context,
        Compilation compilation,
        Target target,
        List<Invocation> invocations
    )
    {
        var result = new List<Invocation>();
        foreach (var invocation in invocations)
        {
            var node = invocation.Tree.GetRoot(context.CancellationToken).FindNode(invocation.Span);

            if (invocation.InvalidArgument is not null && !target.HasDomain)
            {
                // A call inside the target's own body is part of the frozen
                // computation, not an independent call site. At runtime it runs
                // the original method, and during the freeze the wrapper runs it
                // natively, so a recursive call there never needs freezing and
                // reporting it would be noise.
                var insideOwnBody =
                    invocation.Tree == target.Tree && target.MethodSpan.Contains(invocation.Span);
                if (!insideOwnBody)
                {
                    context.ReportDiagnostic(
                        GenerationError
                            .AtFormat(
                                Descriptors.ArgumentNotConstant,
                                node,
                                invocation.InvalidArgument,
                                target.MethodName
                            )
                            .ToDiagnostic()
                    );
                }

                continue;
            }

            if (invocation.NotInterceptable)
            {
                var descriptor = SupportsInterceptors(compilation)
                    ? Descriptors.CallNotInterceptable
                    : Descriptors.InterceptorsRequireCSharp12;
                context.ReportDiagnostic(
                    GenerationError.AtFormat(descriptor, node, target.MethodName).ToDiagnostic()
                );
                continue;
            }

            result.Add(invocation);
        }

        return result.ToImmutableArray();
    }

    private static bool SupportsInterceptors(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (
                tree.Options is CSharpParseOptions parseOptions
                && parseOptions.LanguageVersion >= LanguageVersion.CSharp12
            )
            {
                return true;
            }
        }

        return false;
    }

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

    // The attribute has to be found as the compiler resolved it, not as it was
    // spelled: a qualified [global::Augur.CompileTime(...)] or an aliased
    // attribute is the same attribute, and a method can also carry an unrelated
    // attribute that happens to be spelled CompileTime. Reading the wrong one
    // would quietly drop the domain and report AUGUR005 at every call site.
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

    private static string? FindVariableReference(
        ExpressionSyntax expression,
        SemanticModel semanticModel,
        CancellationToken cancellationToken
    )
    {
        return expression
            .DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Where(identifier =>
                IsVariable(semanticModel.GetSymbolInfo(identifier, cancellationToken).Symbol)
            )
            .Select(identifier => identifier.Identifier.Text)
            .FirstOrDefault();
    }

    private static bool IsVariable(ISymbol? symbol)
    {
        if (symbol is ILocalSymbol || symbol is IParameterSymbol)
        {
            return true;
        }

        return symbol is IFieldSymbol field && !field.IsConst;
    }
}
