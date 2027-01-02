using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Augur;

/// <summary>
/// The rewriters behind the ready-made stubs. They live here rather than in the
/// injected source so the injection carries no Roslyn types: a consumer needs
/// Roslyn only when it writes a rewriter of its own.
/// </summary>
internal static class Rewriters
{
    internal const string UnrollLoopName = "UnrollLoop";
    internal const string UnrollTableLoopName = "UnrollTableLoop";

    /// <summary>
    /// The rewriter a ready-made stub names, or null when the name is not one
    /// of the built-ins. The result is the emitted syntax for the call site.
    /// </summary>
    internal static SyntaxNode? Invoke(
        string name,
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> literals
    ) =>
        name switch
        {
            UnrollLoopName => UnrollLoop(template, literals),
            UnrollTableLoopName => UnrollTableLoop(template, literals),
            _ => null,
        };

    /// <summary>
    /// One substituted copy of the template per frozen value, as statements. A
    /// block body stays a block, so each copy keeps its own scope.
    /// </summary>
    internal static BlockSyntax UnrollLoop(
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> literals
    )
    {
        var statements = ImmutableArray.CreateBuilder<StatementSyntax>();

        foreach (var literal in literals)
        {
            statements.Add(Substitute(template, literal));
        }

        return SyntaxFactory.Block(statements.ToImmutable());
    }

    /// <summary>
    /// One substituted copy of the template per frozen value, as collection
    /// entries: the comptime lookup table.
    /// </summary>
    internal static ExpressionSyntax UnrollTableLoop(
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> literals
    )
    {
        var elements = ImmutableArray.CreateBuilder<CollectionElementSyntax>();

        foreach (var literal in literals)
        {
            elements.Add(SyntaxFactory.ExpressionElement(SubstituteExpression(template, literal)));
        }

        return SyntaxFactory.CollectionExpression(
            SyntaxFactory.SeparatedList(elements.ToImmutable())
        );
    }

    private static StatementSyntax Substitute(
        LambdaExpressionSyntax template,
        ExpressionSyntax literal
    )
    {
        var visited = new ParameterSubstitution(ParameterName(template), literal).Visit(
            template.Body
        );

        // A block body is already a statement, and keeping it as one gives
        // each copy its own scope.
        if (visited is BlockSyntax block)
        {
            return block;
        }

        return SyntaxFactory.ExpressionStatement((ExpressionSyntax)visited!);
    }

    private static ExpressionSyntax SubstituteExpression(
        LambdaExpressionSyntax template,
        ExpressionSyntax literal
    ) =>
        (ExpressionSyntax)
            new ParameterSubstitution(ParameterName(template), literal).Visit(template.Body)!;

    private static string ParameterName(LambdaExpressionSyntax template) =>
        template switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.ValueText,
            ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized
                .ParameterList
                .Parameters[0]
                .Identifier
                .ValueText,
            _ => string.Empty,
        };

    /// <summary>
    /// Replaces the references to the lambda's parameter. A member access and
    /// an argument label only carry the name, so those are left alone, and a
    /// nested declaration that reuses the name shadows it.
    /// </summary>
    private sealed class ParameterSubstitution : CSharpSyntaxRewriter
    {
        private readonly string name;
        private readonly ExpressionSyntax replacement;

        internal ParameterSubstitution(string name, ExpressionSyntax replacement)
        {
            this.name = name;
            this.replacement = replacement;
        }

        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            switch (node)
            {
                case IdentifierNameSyntax identifier
                    when Matches(identifier.Identifier.ValueText, name)
                        // A member's name and an argument's label only carry the text,
                        // so those stay untouched and only real references are swapped.
                        && identifier.Parent is not NameColonSyntax
                        && (
                            identifier.Parent is not MemberAccessExpressionSyntax access
                            || ReferenceEquals(access.Name, identifier)
                        ):
                    // The literal inherits the identifier's trivia, or the
                    // spacing around the substituted expression collapses.
                    return replacement
                        .WithLeadingTrivia(identifier.GetLeadingTrivia())
                        .WithTrailingTrivia(identifier.GetTrailingTrivia());
            }

            if (node is not null && ShadowsParameter(node, name))
            {
                // A declaration inside the template reuses the name for its own
                // scope, so the references below it are not the parameter's.
                return node;
            }

            return base.Visit(node);
        }

        private static bool Matches(string text, string name) =>
            string.Equals(text, name, StringComparison.Ordinal);

        private static bool ShadowsParameter(SyntaxNode node, string name) =>
            node switch
            {
                SimpleLambdaExpressionSyntax simple => Matches(
                    simple.Parameter.Identifier.ValueText,
                    name
                ),
                ParenthesizedLambdaExpressionSyntax parenthesized =>
                    parenthesized.ParameterList.Parameters.Any(parameter =>
                        Matches(parameter.Identifier.ValueText, name)
                    ),
                VariableDeclarationSyntax declaration => declaration.Variables.Any(variable =>
                    Matches(variable.Identifier.ValueText, name)
                ),
                _ => false,
            };
    }
}
