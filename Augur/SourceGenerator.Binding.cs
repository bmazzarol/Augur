using System.Collections.Immutable;
using System.Globalization;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Augur;

/// <summary>
/// The invocation side of the pipeline: call sites are read into bound
/// argument groups, positional and named, against the domain or parameter
/// positions the target declares.
/// </summary>
public sealed partial class SourceGenerator
{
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
}
