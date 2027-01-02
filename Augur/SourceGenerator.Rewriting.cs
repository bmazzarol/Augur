using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Augur;

#region Records

/// <summary>
/// One <c>[CompileTimeRewrite]</c>-attributed stub parameter: the anchor a
/// rewrite hangs from. Everything the transform can read cheaply is captured
/// here; the validation and the unfolding happen in the source output stage.
/// </summary>
internal readonly record struct RewriteStub(
    string StubKey,
    string StubMethodName,
    string TriggerName,
    bool AttributeOnFirstParameter,
    bool StubIsStatic,
    bool StubReturnsVoid,
    int ParameterCount,
    RewriteShape? TemplateShape,
    bool DomainIsCollection,
    ITypeSymbol ContainerType,
    SyntaxNode AttributeNode
);

/// <summary>
/// What a stub's template unfolds into: statements for an
/// <c>Action&lt;T&gt;</c> template on a void stub, expressions for a
/// <c>Func&lt;T, N&gt;</c> template on a value-returning stub.
/// </summary>
internal enum RewriteShape
{
    Statements,
    Expressions,
}

/// <summary>
/// One call site of a rewrite stub.
/// </summary>
internal readonly record struct RewriteCall(string StubKey, SyntaxTree Tree, TextSpan Span);

/// <summary>
/// A rewrite ready to render: the re-emitted containing method, the
/// interceptors that make callers see it, the usings its body needs, and
/// the invocations found inside the rewritten body, folded into the
/// [CompileTime] pipeline so freezing survives there too.
/// </summary>
internal readonly record struct RewritePlan(
    string StubMethodName,
    string ContainerNamespace,
    string ContainingFullName,
    EquatableArray<ContainerLevel> Chain,
    string ContainerModifiers,
    int Ordinal,
    string MemberName,
    string RewrittenMember,
    EquatableArray<string> InterceptAttributes,
    EquatableArray<string> Usings,
    EquatableArray<Invocation> Folded,
    EquatableArray<string> HelperNames,
    SyntaxNode LocationNode
);

#endregion


/// <summary>
/// The rewrite side of the pipeline: a parameter attributed with
/// <c>[CompileTimeRewrite]</c> turns its stub's call sites into syntax. The
/// domain argument freezes once, the lambda template is cloned once per frozen
/// value, and the containing method is re-emitted with the calls replaced - the
/// rewritten body is the method itself, so the template can reference its
/// locals.
/// </summary>
public sealed partial class SourceGenerator
{
    private static readonly string IterableFullName = "System.Collections.IEnumerable";

    #region Transforms

    private static RewriteStub? ToRewriteStub(GeneratorAttributeSyntaxContext context)
    {
        var symbol = context.TargetSymbol as IParameterSymbol;
        if (symbol is null)
        {
            return null;
        }

        var method = symbol.ContainingSymbol as IMethodSymbol;
        if (method is null)
        {
            return null;
        }

        var attribute = context.Attributes.FirstOrDefault(candidate =>
            IsCompileTimeRewriteAttributeType(candidate.AttributeClass)
        );
        if (attribute is null)
        {
            return null;
        }

        var trigger =
            attribute.ConstructorArguments.Length == 1
                ? attribute.ConstructorArguments[0].Value as string ?? string.Empty
                : string.Empty;

        return new RewriteStub(
            MethodKey(method),
            method.Name,
            trigger,
            symbol.Ordinal == 0,
            method.IsStatic,
            method.ReturnsVoid,
            method.Parameters.Length,
            TemplateShapeOf(method.Parameters[method.Parameters.Length - 1].Type),
            IsCollectionType(symbol.Type),
            method.ContainingType,
            context.TargetNode
        );
    }

    private static bool IsCompileTimeRewriteAttributeType(ITypeSymbol? type)
    {
        return type is not null
            && string.Equals(type.Name, RewriteAttributeName, StringComparison.Ordinal)
            && string.Equals(
                type.ContainingNamespace?.ToDisplayString(),
                AttributeNamespace,
                StringComparison.Ordinal
            );
    }

    // The delegate shape decides which syntax node the template carries: the
    // generator never guesses from the lambda's own shape.
    private static RewriteShape? TemplateShapeOf(ITypeSymbol templateType)
    {
        if (templateType is not INamedTypeSymbol named)
        {
            return null;
        }

        var definition = DefinitionName(named.OriginalDefinition);
        return definition switch
        {
            "System.Action`1" => RewriteShape.Statements,
            "System.Func`2" => RewriteShape.Expressions,
            _ => null,
        };
    }

    private static bool IsCollectionType(ITypeSymbol type)
    {
        return type is IArrayTypeSymbol
            || type.AllInterfaces.Any(interfaceType =>
                string.Equals(
                    DefinitionName(interfaceType.OriginalDefinition),
                    IterableFullName,
                    StringComparison.Ordinal
                )
            );
    }

    private static RewriteCall? ToRewriteCall(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var method =
            context.SemanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol
            as IMethodSymbol;
        if (method is null || !HasRewriteStubFirstParameter(method))
        {
            return null;
        }

        // The call site binds the reduced symbol (Unroll<char, char>); the stub
        // is declared generic. The original definition is the identity both
        // sides share.
        return new RewriteCall(
            MethodKey(method.OriginalDefinition),
            invocation.SyntaxTree,
            invocation.Span
        );
    }

    private static bool HasRewriteStubFirstParameter(IMethodSymbol method)
    {
        return method.Parameters.Length > 0
            && method
                .Parameters[0]
                .GetAttributes()
                .Any(attribute => IsCompileTimeRewriteAttributeType(attribute.AttributeClass));
    }

    #endregion

    #region Orchestration

    private static ImmutableArray<RewritePlan> ComputeRewritePlans(
        SourceProductionContext context,
        Compilation compilation,
        ImmutableArray<RewriteStub?> stubs,
        ImmutableArray<RewriteCall?> calls,
        CancellationToken cancellationToken
    )
    {
        var operations = new List<RewriteOperation>();
        var plans = new List<RewritePlan>();
        var errors = new List<GenerationError>();

        foreach (var candidate in stubs)
        {
            if (candidate is not RewriteStub stub)
            {
                continue;
            }

            // The link is validated before the call check: a stub whose
            // attribute sits on a later parameter has no call discovery keyed
            // to it, and the broken link is the truer report of the two.
            var link = ValidateRewriteLink(stub, IsInjectedStub(stub));
            if (link.IsErr)
            {
                errors.AddRange(Failures(link));
                continue;
            }

            var stubCalls = CallsForStub(calls, stub);
            if (stubCalls.Count == 0 && !IsInjectedStub(stub))
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteStubHasNoCallSite,
                        stub.AttributeNode,
                        stub.StubMethodName
                    )
                );
                continue;
            }

            if (!stub.DomainIsCollection)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteDomainNotIterable,
                        stub.AttributeNode,
                        stub.StubMethodName,
                        "the stub's first parameter is not a collection"
                    )
                );
                continue;
            }

            if (stub.TemplateShape is not RewriteShape shape)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteNoTemplate,
                        stub.AttributeNode,
                        stub.StubMethodName,
                        "the stub's last parameter is not Action<T> or Func<T, N>"
                    )
                );
                continue;
            }

            // The delegate shape and the stub's return type are paired: a void
            // stub unfolds into statements, a value-returning stub into
            // expressions. A mismatch has no call-site shape to unfold into.
            var paired =
                shape == RewriteShape.Statements ? stub.StubReturnsVoid : !stub.StubReturnsVoid;
            if (!paired)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteNoTemplate,
                        stub.AttributeNode,
                        stub.StubMethodName,
                        "a void stub unfolds into statements with Action<T>, and a value-returning stub into expressions with Func<T, N>"
                    )
                );
                continue;
            }

            foreach (var call in stubCalls)
            {
                var operation = ReadRewriteOperation(
                    compilation,
                    stub.StubMethodName,
                    stub.TriggerName,
                    stub.ContainerType,
                    IsInjectedStub(stub),
                    shape,
                    call,
                    cancellationToken
                );
                if (operation.IsOk)
                {
                    operations.Add(operation.Unwrap());
                }
                else
                {
                    errors.AddRange(Failures(operation));
                }
            }
        }

        // One plan per containing method: every rewrite inside the method lands
        // in the single re-emitted carrier. First-seen order keeps the ordinals
        // - and with them the member and wrapper names - deterministic.
        var groups = operations
            .GroupBy(operation => (operation.Containing.SyntaxTree, operation.Containing.SpanStart))
            .ToList();

        for (var ordinal = 0; ordinal < groups.Count; ordinal++)
        {
            var group = groups[ordinal];
            var plan = BuildRewritePlan(
                compilation,
                group.ToList(),
                ordinal,
                errors,
                cancellationToken
            );
            if (plan is not null)
            {
                plans.Add(plan.Value);
            }
        }

        context.ReportDiagnostics(errors);
        return plans.ToImmutableArray();
    }

    // The injected ready-made stub is infrastructure: sitting uncalled in a
    // compilation that never uses Unroll is normal, not a user mistake to
    // name. The name alone does not settle it - a user file can carry it - so
    // the tree is matched against the source as injected.
    private static bool IsInjectedStub(RewriteStub stub)
    {
        var tree = stub.AttributeNode.SyntaxTree;

        return string.Equals(
                System.IO.Path.GetFileName(tree.FilePath),
                UnrollsHintName,
                StringComparison.Ordinal
            ) && string.Equals(tree.ToString(), UnrollsSource.ToString(), StringComparison.Ordinal);
    }

    // The located failures a failed result carries, empty for a success.
    private static ImmutableArray<GenerationError> Failures<T>(Result<T> result) =>
        result.IsErr
            ? ((Err<T>)result).Errors.ToImmutableArray()
            : ImmutableArray<GenerationError>.Empty;

    private static List<RewriteCall> CallsForStub(
        ImmutableArray<RewriteCall?> calls,
        RewriteStub stub
    )
    {
        return calls
            .Where(call =>
                call is RewriteCall value
                && string.Equals(value.StubKey, stub.StubKey, StringComparison.Ordinal)
            )
            .Select(static call => call!.Value)
            .ToList();
    }

    // The stub shape and the trigger: the link the attribute draws. Every part
    // of the link is checked here, because a stub that is not static, or a
    // trigger that is not a static method the rewrite can reach, is the same
    // failure - the named rewrite does not resolve.
    private static Result<ImmutableArray<GenerationError>> ValidateRewriteLink(
        RewriteStub stub,
        bool injected
    )
    {
        var errors = new List<GenerationError>();

        GenerationError Broken(string reason) =>
            GenerationError.AtFormat(
                Descriptors.RewriteLinkBroken,
                stub.AttributeNode,
                stub.StubMethodName,
                reason,
                stub.TriggerName
            );

        if (!stub.StubIsStatic)
        {
            errors.Add(Broken("the stub is not static"));
        }

        if (!stub.AttributeOnFirstParameter)
        {
            errors.Add(Broken("the attribute is not on the stub's first parameter"));
        }

        if (stub.ParameterCount != 2)
        {
            errors.Add(
                Broken(
                    stub.ParameterCount < 2
                        ? "the stub declares no template parameter"
                        : "the stub declares a middle parameter the rewrite cannot forward"
                )
            );
        }

        if (stub.TriggerName.Length == 0)
        {
            errors.Add(Broken("the attribute names no trigger method"));
        }
        else if (!injected && FindTrigger(stub) is null)
        {
            // A ready-made stub's rewriter is the generator's own, so its name is
            // not expected to resolve on the stub's containing type.
            errors.Add(
                Broken(
                    "'"
                        + stub.TriggerName
                        + "' does not resolve to a static method the rewrite can invoke"
                )
            );
        }

        return errors.Count == 0
            ? Result.Ok(ImmutableArray<GenerationError>.Empty)
            : Result.Err<ImmutableArray<GenerationError>>(errors);
    }

    private static IMethodSymbol? FindTrigger(RewriteStub stub)
    {
        foreach (
            var member in stub.ContainerType.GetMembers(stub.TriggerName).OfType<IMethodSymbol>()
        )
        {
            if (
                member.IsStatic
                && member.DeclaredAccessibility is Accessibility.Internal or Accessibility.Public
            )
            {
                return member;
            }
        }

        return null;
    }

    /// <summary>
    /// One validated call site of a stub, waiting for its domain to evaluate.
    /// </summary>
    private readonly record struct RewriteOperation(
        MethodDeclarationSyntax Containing,
        InvocationExpressionSyntax Invocation,
        ExpressionStatementSyntax? ContainingStatement,
        string DomainSource,
        LambdaExpressionSyntax Template,
        RewriteShape Shape,
        string StubMethodName,
        string RewriterName,
        ITypeSymbol RewriterContainer,
        bool BuiltInRewriter,
        int DomainIndex
    );

    private static Result<RewriteOperation> ReadRewriteOperation(
        Compilation compilation,
        string stubMethodName,
        string rewriterName,
        ITypeSymbol rewriterContainer,
        bool builtInRewriter,
        RewriteShape shape,
        RewriteCall call,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<GenerationError>();

        var tree = call.Tree;
        var model = compilation.GetSemanticModel(tree);
        // A rewrite invoked as an argument shares its span with that argument,
        // and FindNode's tie can land on the argument instead. The invocation
        // is the one node with the span among the match's descendants.
        var found = tree.GetRoot(cancellationToken).FindNode(call.Span);
        var node =
            found as InvocationExpressionSyntax
            ?? found
                ?.DescendantNodesAndSelf()
                .FirstOrDefault(n =>
                    n is InvocationExpressionSyntax candidate && candidate.Span == call.Span
                ) as InvocationExpressionSyntax;
        if (node is null)
        {
            return Result.Err<RewriteOperation>(
                new[]
                {
                    GenerationError.AtFormat(
                        Descriptors.RewriteNoTemplate,
                        tree.GetRoot(cancellationToken).FindNode(call.Span),
                        stubMethodName,
                        "the call site could not be found in its tree"
                    ),
                }
            );
        }

        var arguments = node.ArgumentList.Arguments;
        var domainArgument = arguments.Count > 0 ? arguments[0].Expression : null;
        var templateArgument =
            arguments.Count > 0 ? arguments[arguments.Count - 1].Expression : null;

        if (domainArgument is null || templateArgument is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteNoTemplate,
                    node,
                    stubMethodName,
                    "the call site passes no domain or template"
                )
            );
        }

        // The domain argument: a [CompileTime] method call or a static readonly
        // field. Anything else has nothing frozen to unfold over.
        if (domainArgument is not null)
        {
            var domainSymbol = model.GetSymbolInfo(domainArgument, cancellationToken).Symbol;
            var isFrozenCall =
                domainSymbol is IMethodSymbol domainMethod
                && HasCompileTimeAttribute(domainMethod)
                && !domainMethod.IsGenericMethod
                && domainMethod.Parameters.Length == 0;
            var isFrozenField =
                domainSymbol is IFieldSymbol domainField
                && domainField.IsStatic
                && domainField.IsReadOnly;

            if (!isFrozenCall && !isFrozenField)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteDomainNotIterable,
                        domainArgument,
                        stubMethodName,
                        "the domain argument is not a [CompileTime] method call or a static readonly field"
                    )
                );
            }
        }

        // The template argument: a lambda. The delegate shape was settled on the
        // stub; the call site has to honour it with a lambda.
        var lambda = templateArgument as LambdaExpressionSyntax;
        if (lambda is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteNoTemplate,
                    templateArgument ?? node,
                    stubMethodName,
                    "the template argument is not a lambda"
                )
            );
        }

        // The containing method: the carrier the rewritten body lands in. A
        // local function is not a type member, so it cannot carry one.
        var containing = FindContainingMethod(node);
        if (containing is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteContainingShape,
                    node,
                    stubMethodName,
                    ContainingNameFor(node),
                    "the call does not sit inside a method declaration on a type"
                )
            );
        }

        // A statement rewrite replaces the call's whole statement, so the call
        // must be the statement, a direct child of the method body, and the
        // method must have a block body to splice into.
        ExpressionStatementSyntax? containingStatement = null;
        if (shape == RewriteShape.Statements && containing is not null)
        {
            containingStatement = node.Parent as ExpressionStatementSyntax;
            if (
                containingStatement is null
                || containingStatement.Expression != node
                || !ReferenceEquals(containingStatement.Parent, containing.Body)
            )
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteContainingShape,
                        node,
                        stubMethodName,
                        containing.Identifier.Text,
                        "a statement rewrite must be the whole statement of a block-bodied method"
                    )
                );
            }
        }

        if (errors.Count > 0)
        {
            return Result.Err<RewriteOperation>(errors);
        }

        return Result.Ok(
            new RewriteOperation(
                containing!,
                node,
                containingStatement,
                domainArgument!.ToString(),
                lambda!,
                shape,
                stubMethodName,
                rewriterName,
                rewriterContainer,
                builtInRewriter,
                -1
            )
        );
    }

    // The name the refusal addresses when there is no method declaration to
    // address: a local function's own name, or a marker when the call sits
    // nowhere a carrier could live.
    private static string ContainingNameFor(SyntaxNode node)
    {
        var member = node.Ancestors()
            .FirstOrDefault(a => a is MethodDeclarationSyntax or LocalFunctionStatementSyntax);
        return member switch
        {
            MethodDeclarationSyntax method => method.Identifier.Text,
            LocalFunctionStatementSyntax local => local.Identifier.Text,
            _ => "(outside a method)",
        };
    }

    // A return statement of the template body exits the containing method once
    // spliced; a return inside a nested lambda exits that lambda and is fine.
    private static bool ReturnsFromTemplate(BlockSyntax block) =>
        block
            .DescendantNodes()
            .OfType<ReturnStatementSyntax>()
            .Any(returnStatement =>
                returnStatement
                    .Ancestors()
                    .TakeWhile(ancestor => !ReferenceEquals(ancestor, block))
                    .All(ancestor => ancestor is not LambdaExpressionSyntax)
            );

    private static MethodDeclarationSyntax? FindContainingMethod(SyntaxNode node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is MethodDeclarationSyntax method)
            {
                return method;
            }

            if (current is LocalFunctionStatementSyntax)
            {
                return null;
            }
        }

        return null;
    }

    #endregion

    #region Plan building

    private static RewritePlan? BuildRewritePlan(
        Compilation compilation,
        List<RewriteOperation> group,
        int ordinal,
        List<GenerationError> errors,
        CancellationToken cancellationToken
    )
    {
        var containing = group[0].Containing;
        var containingMethodName = containing.Identifier.Text;
        var containerNamespace = ContainerNamespaceOf(containing);
        var chain = ContainerChain(containing);
        var containerModifiers = ContainerModifiersOf(containing);
        var fullName =
            (containerNamespace.Length > 0 ? containerNamespace + "." : string.Empty)
            + string.Join(".", chain.Select(level => level.Name));

        // The carrier rides the receiver's partial part, so the receiver rules
        // are the receiver rules: a namespace and a partial chain.
        if (containerNamespace.Length == 0)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ReceiverInGlobalNamespace,
                    containing,
                    containingMethodName
                )
            );
            return null;
        }

        if (chain.Any(level => !level.IsPartial))
        {
            var nonPartial = chain.First(level => !level.IsPartial);
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ContainingTypeNotPartial,
                    containing,
                    containingMethodName,
                    nonPartial.Name
                )
            );
            return null;
        }

        // Each distinct domain source gets one wrapper call, evaluated once per
        // plan - the same domain written at two call sites is one evaluation.
        var domainSources = new List<string>();
        var domainIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var operations = new List<RewriteOperation>();
        foreach (var operation in group)
        {
            if (!domainIndexes.TryGetValue(operation.DomainSource, out var index))
            {
                index = domainSources.Count;
                domainSources.Add(operation.DomainSource);
                domainIndexes[operation.DomainSource] = index;
            }

            operations.Add(operation with { DomainIndex = index });
        }

        var evaluated = EvaluateDomains(
            compilation,
            containerNamespace,
            chain,
            domainSources.ToImmutableArray(),
            ordinal,
            group[0].StubMethodName,
            containing
        );
        if (evaluated.IsErr)
        {
            errors.AddRange(Failures(evaluated));
            return null;
        }

        var entriesBySource = evaluated.Unwrap();

        var working = ApplyReplacements(
            compilation,
            containing,
            operations,
            entriesBySource,
            errors
        );

        // The carrier re-declares the containing method under a distinct name:
        // a same-name interceptor does not merge (CS0111), and the rename is
        // what lets the carrier and the original coexist in one partial type.
        var memberName =
            containingMethodName + "_Rewrite" + ordinal.ToString(CultureInfo.InvariantCulture);
        var member = working.WithIdentifier(SyntaxFactory.Identifier(memberName));
        var rendered = member.ToFullString();

        var model = compilation.GetSemanticModel(containing.SyntaxTree);
        var containingSymbol =
            model.GetDeclaredSymbol(containing, cancellationToken) as IMethodSymbol;
        var interceptAttributes = ContainingCallSiteAttributes(
            compilation,
            containingSymbol,
            cancellationToken
        );
        errors.AddRange(
            UninterceptableReferences(
                compilation,
                containingSymbol,
                containingMethodName,
                cancellationToken
            )
        );

        var helperNames = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entries in entriesBySource)
        {
            foreach (var entry in entries)
            {
                CollectHelperNames(entry, helperNames);
            }
        }

        var hintName =
            Renderer.SafeName(chain[chain.Count - 1].Name)
            + "."
            + Renderer.SafeName(memberName)
            + ".Rewrite.g.cs";

        var plan = new RewritePlan(
            group[0].StubMethodName,
            containerNamespace,
            fullName,
            chain,
            containerModifiers,
            ordinal,
            memberName,
            rendered,
            interceptAttributes.ToImmutableArray(),
            CollectUsings(containing.SyntaxTree, cancellationToken),
            ImmutableArray<Invocation>.Empty,
            helperNames.ToImmutableArray(),
            containing
        );

        // Two-pass: the rendered file is parsed and its [CompileTime] call
        // sites folded into the target pipeline, so freezing survives inside
        // rewritten bodies. The fold tree carries the hint name as its path,
        // because the interceptor attribute matches call sites by file.
        var fileText = Renderer.Render(plan, ImmutableArray<string>.Empty);
        var foldTree = CSharpSyntaxTree
            .ParseText(
                fileText,
                (CSharpParseOptions)containing.SyntaxTree.Options,
                cancellationToken: cancellationToken
            )
            .WithFilePath(hintName);
        var folded = FoldInvocations(compilation, foldTree, cancellationToken);

        return plan with
        {
            Folded = folded,
        };
    }

    private static string ContainerNamespaceOf(SyntaxNode node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is NamespaceDeclarationSyntax block)
            {
                return block.Name.ToString();
            }

            if (current is FileScopedNamespaceDeclarationSyntax fileScoped)
            {
                return fileScoped.Name.ToString();
            }

            if (current is CompilationUnitSyntax)
            {
                return string.Empty;
            }
        }

        return string.Empty;
    }

    // The compile-time wrapper that evaluates the rewrite domains. It nests
    // inside the receiver's own chain, so private members are reachable from
    // it - the same reason the interceptor rides the receiver's partial part.
    private static Result<ImmutableArray<ImmutableArray<string>>> EvaluateDomains(
        Compilation compilation,
        string containerNamespace,
        EquatableArray<ContainerLevel> chain,
        ImmutableArray<string> domainSources,
        int ordinal,
        string stubMethodName,
        SyntaxNode locationNode
    )
    {
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated />");
        Renderer.ContainerHeaderParts(builder, containerNamespace, chain, string.Empty);
        var indent = Renderer.MemberIndent(containerNamespace, chain);
        builder.AppendLine();
        builder
            .Append(indent)
            .Append("internal static class Wrapper_Rewrite")
            .AppendLine(ordinal.ToString(CultureInfo.InvariantCulture));
        builder.Append(indent).AppendLine("{");
        for (var index = 0; index < domainSources.Length; index++)
        {
            builder
                .Append(indent)
                .Append("    public static object Call")
                .Append(index.ToString(CultureInfo.InvariantCulture))
                .Append("() => ")
                .Append(domainSources[index])
                .AppendLine(";");
        }

        builder.Append(indent).AppendLine("}");
        Renderer.ContainerFooterParts(builder, containerNamespace, chain);

        var typeName =
            (containerNamespace.Length > 0 ? containerNamespace + "." : string.Empty)
            + string.Join("+", chain.Select(level => level.Name))
            + "+Wrapper_Rewrite"
            + ordinal.ToString(CultureInfo.InvariantCulture);

        return CompileAndLoadWrapper(
                compilation,
                builder.ToString(),
                typeName,
                locationNode,
                stubMethodName,
                Descriptors.RewriteEmitFailed
            )
            .FlatMap(
                wrapperType =>
                {
                    // A local list: a warning from another method's plan - a
                    // reference the carrier cannot intercept - must not fail
                    // this method's domain evaluation.
                    var domainErrors = new List<GenerationError>();
                    return EvaluateCalls(
                        wrapperType,
                        domainSources,
                        stubMethodName,
                        locationNode,
                        domainErrors
                    );
                },
                Descriptors.RewriteDomainNotIterable
            );
    }

    private static Result<ImmutableArray<ImmutableArray<string>>> EvaluateCalls(
        Type wrapperType,
        ImmutableArray<string> domainSources,
        string stubMethodName,
        SyntaxNode locationNode,
        List<GenerationError> errors
    )
    {
        GenerationError IterationFailure(string reason) =>
            GenerationError.AtFormat(
                Descriptors.RewriteDomainNotIterable,
                locationNode,
                stubMethodName,
                reason
            );

        var results = new List<ImmutableArray<string>>();

        for (var index = 0; index < domainSources.Length; index++)
        {
            var call = wrapperType.GetMethod("Call" + index.ToString(CultureInfo.InvariantCulture));
            if (call is null)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteEmitFailed,
                        locationNode,
                        stubMethodName,
                        "the carrier's accessor 'Call"
                            + index.ToString(CultureInfo.InvariantCulture)
                            + "' was not emitted"
                    )
                );
                continue;
            }

            object? value;
            try
            {
                value = call.Invoke(null, null);
            }
            catch (TargetInvocationException ex)
            {
                errors.Add(IterationFailure(ex.InnerException?.Message ?? ex.Message));
                continue;
            }
            catch (Exception ex)
            {
                errors.Add(IterationFailure(ex.Message));
                continue;
            }

            if (value is null)
            {
                errors.Add(IterationFailure("the frozen value is not iterable"));
                continue;
            }

            if (value is not IEnumerable enumerable)
            {
                errors.Add(IterationFailure("the frozen value is not iterable"));
                continue;
            }

            var entries = new List<string>();
            var total = 0;
            foreach (var element in enumerable)
            {
                if (!Serializer.Serialize(element, FrozenSurface.Runtime).Try(out var entry))
                {
                    errors.Add(
                        IterationFailure(
                            "an element of the frozen value cannot be serialized to C# source"
                        )
                    );
                    break;
                }

                entries.Add(entry);
                total += entry.Length;
            }

            if (total > MaxDomainSerializedLength)
            {
                errors.Add(
                    IterationFailure(
                        "the frozen values serialize to "
                            + total.ToString(CultureInfo.InvariantCulture)
                            + " characters, beyond the limit of "
                            + MaxDomainSerializedLength.ToString(CultureInfo.InvariantCulture)
                    )
                );
                continue;
            }

            results.Add(entries.ToImmutableArray());
        }

        return errors.Count == 0
            ? Result.Ok(results.ToImmutableArray())
            : Result.Err<ImmutableArray<ImmutableArray<string>>>(errors);
    }

    #endregion

    #region Substitution and re-emit

    /// <summary>
    /// One operation's unfolded result: the statements that replace its
    /// statement, or the collection expression that replaces its call.
    /// </summary>
    private readonly record struct RewriteReplacement(
        RewriteOperation Operation,
        ImmutableArray<StatementSyntax> Statements,
        ExpressionSyntax? Collection
    );

    // One pass over the body, so no splice shifts a position or rebuilds a
    // subtree another operation still targets: every rewrite in the method
    // lands together in the single re-emitted carrier.
    private static MethodDeclarationSyntax ApplyReplacements(
        Compilation compilation,
        MethodDeclarationSyntax working,
        List<RewriteOperation> operations,
        ImmutableArray<ImmutableArray<string>> entriesBySource,
        List<GenerationError> errors
    )
    {
        var replacements = new List<RewriteReplacement>();
        foreach (var operation in operations)
        {
            var replacement = BuildReplacement(
                compilation,
                operation,
                entriesBySource[operation.DomainIndex],
                errors
            );
            if (replacement is not null)
            {
                replacements.Add(replacement.Value);
            }
        }

        // A rewrite inside another rewrite's template cannot land: the outer
        // replacement is precomputed from the template's source, so folding
        // the inner expansion into it would need the inner rewrite expanded
        // twice. Report it and let the outer replacement carry the call.
        var containingName = working.Identifier.Text;
        var nested = new bool[replacements.Count];
        for (var i = 0; i < replacements.Count; i++)
        {
            for (var j = 0; j < replacements.Count; j++)
            {
                if (i == j)
                {
                    continue;
                }

                if (
                    ContainsNode(
                        replacements[j].Operation.Template,
                        replacements[i].Operation.Invocation
                    )
                )
                {
                    nested[i] = true;
                    errors.Add(
                        GenerationError.AtFormat(
                            Descriptors.RewriteContainingShape,
                            replacements[i].Operation.Invocation,
                            replacements[i].Operation.StubMethodName,
                            containingName,
                            "a rewrite nested inside another rewrite's template cannot land in the precomputed outer replacement"
                        )
                    );
                    break;
                }
            }
        }

        var collections = new Dictionary<InvocationExpressionSyntax, ExpressionSyntax>();
        var statementReplacements =
            new Dictionary<StatementSyntax, ImmutableArray<StatementSyntax>>();
        foreach (var replacement in replacements)
        {
            if (nested[replacements.IndexOf(replacement)])
            {
                continue;
            }

            if (replacement.Operation.Shape == RewriteShape.Statements)
            {
                statementReplacements[replacement.Operation.ContainingStatement!] =
                    replacement.Statements;
            }
            else
            {
                collections[replacement.Operation.Invocation] = replacement.Collection!;
            }
        }

        var substituter = new CollectionSubstituter(collections);

        if (working.Body is BlockSyntax body)
        {
            var newStatements = new List<StatementSyntax>();
            foreach (var statement in body.Statements)
            {
                if (statementReplacements.TryGetValue(statement, out var statements))
                {
                    newStatements.AddRange(statements);
                    continue;
                }

                var revised = statement;
                if (collections.Count > 0)
                {
                    revised = substituter.Visit(revised) as StatementSyntax ?? revised;
                }

                newStatements.Add(revised);
            }

            // The existing block keeps its brace tokens and their trivia: an
            // #if before the body or an #endif on the closing brace survive the
            // splice.
            return working.WithBody(body.WithStatements(SyntaxFactory.List(newStatements)));
        }

        // An expression-bodied method carries expression replacements only.
        return substituter.Visit(working) as MethodDeclarationSyntax ?? working;
    }

    // One descent replaces every rewrite in the method together: sequential
    // ReplaceNode calls would rebuild a sibling another rewrite still targets,
    // and its identity would no longer match.
    private sealed class CollectionSubstituter : CSharpSyntaxRewriter
    {
        private readonly Dictionary<InvocationExpressionSyntax, ExpressionSyntax> _collections;

        public CollectionSubstituter(
            Dictionary<InvocationExpressionSyntax, ExpressionSyntax> collections
        ) => _collections = collections;

        public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (_collections.TryGetValue(node, out var collection))
            {
                return collection;
            }

            return base.VisitInvocationExpression(node) ?? node;
        }
    }

    private static bool ContainsNode(SyntaxNode root, SyntaxNode node) =>
        root.DescendantNodesAndSelf().Any(candidate => ReferenceEquals(candidate, node));

    private static RewriteReplacement? BuildReplacement(
        Compilation compilation,
        RewriteOperation operation,
        ImmutableArray<string> entries,
        List<GenerationError> errors
    )
    {
        var lambdaBody = operation.Template.Body;
        var parameterName = TemplateParameterName(operation.Template);

        if (parameterName is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteNoTemplate,
                    operation.Template,
                    operation.StubMethodName,
                    "the template lambda does not take exactly one parameter"
                )
            );
            return null;
        }

        // A return exits the containing method, not the copy: the template's
        // control flow does not survive the splice.
        if (lambdaBody is BlockSyntax templateBody && ReturnsFromTemplate(templateBody))
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteNoTemplate,
                    operation.Template,
                    operation.StubMethodName,
                    "a block template that returns would exit the containing method, not the copy"
                )
            );
            return null;
        }

        // One substituted copy of the template per frozen value.
        var literals = new List<ExpressionSyntax>();
        foreach (var entry in entries)
        {
            var literal = ParseElement(
                entry,
                operation.StubMethodName,
                operation.Invocation,
                errors
            );
            if (literal is null)
            {
                return null;
            }

            literals.Add(literal);
        }

        // The rewriter is the extension point: the kernel hands it the template
        // and the frozen literals and splices the syntax it returns. The shapes
        // live in the consumer's rewriter, not here.
        var emitted = InvokeRewriter(compilation, operation, literals.ToImmutableArray(), errors);
        if (emitted is null)
        {
            return null;
        }

        // The rewriter's return type is the shape, so a result of the wrong shape
        // is a refusal to name rather than an empty expansion.
        if (operation.Shape == RewriteShape.Statements)
        {
            if (emitted is not BlockSyntax block)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteNoTemplate,
                        operation.Invocation,
                        operation.StubMethodName,
                        "a statement rewrite's rewriter must return a block"
                    )
                );
                return null;
            }

            var statements = block.Statements.ToImmutableArray();

            if (statements.IsEmpty)
            {
                return new RewriteReplacement(operation, statements, null);
            }

            // The replacement statements inherit the replaced statement's
            // trivia, or the indentation and blank lines collapse at the splice.
            statements = statements.SetItem(
                0,
                statements[0].WithLeadingTrivia(operation.ContainingStatement!.GetLeadingTrivia())
            );
            statements = statements.SetItem(
                statements.Length - 1,
                statements[statements.Length - 1]
                    .WithTrailingTrivia(operation.ContainingStatement.GetTrailingTrivia())
            );

            return new RewriteReplacement(operation, statements, null);
        }

        if (emitted is not ExpressionSyntax table)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteNoTemplate,
                    operation.Invocation,
                    operation.StubMethodName,
                    "an expression rewrite's rewriter must return an expression"
                )
            );
            return null;
        }

        return new RewriteReplacement(operation, ImmutableArray<StatementSyntax>.Empty, table);
    }

    // Invokes the stub's syntax rewriter - the extension point - with the
    // template and the frozen literals, and returns the emitted syntax. A
    // ready-made stub's rewriter is the generator's own and runs here; a
    // consumer's rewriter is compiled and invoked through the wrapper machinery,
    // so the syntax crosses into the loaded wrapper and back out.
    private static SyntaxNode? InvokeRewriter(
        Compilation compilation,
        RewriteOperation operation,
        ImmutableArray<ExpressionSyntax> literals,
        List<GenerationError> errors
    )
    {
        if (operation.BuiltInRewriter)
        {
            return InvokeBuiltIn(operation, literals, errors);
        }

        var rewriter = operation
            .RewriterContainer.GetMembers(operation.RewriterName)
            .OfType<IMethodSymbol>()
            .FirstOrDefault(static member => member.IsStatic);

        if (rewriter is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteLinkBroken,
                    operation.Invocation,
                    operation.StubMethodName,
                    "the named rewriter does not resolve",
                    operation.RewriterName
                )
            );
            return null;
        }

        var container = rewriter.ContainingType.ToDisplayString();
        var declaration =
            rewriter.ContainingType.DeclaringSyntaxReferences.Length > 0
                ? rewriter.ContainingType.DeclaringSyntaxReferences[0].GetSyntax()
                    as TypeDeclarationSyntax
                : null;

        // The wrapper nests inside the rewriter's own chain, the way the domain
        // wrapper does, so a rewriter declared in a private nested type stays
        // reachable. Without the declaration it stays at the top level.
        var wrapper = declaration is null
            ? FlatInvokeWrapper(container, operation)
            : NestedInvokeWrapper(container, operation, declaration);

        var loaded = CompileAndLoadWrapper(
            compilation,
            wrapper.Source,
            wrapper.TypeName,
            operation.Invocation,
            operation.StubMethodName,
            Descriptors.RewriteEmitFailed
        );

        if (loaded.IsErr)
        {
            errors.AddRange(Failures(loaded));
            return null;
        }

        var method = loaded.Unwrap().GetMethod("Invoke");

        try
        {
            // The rewriter is the consumer's code: an unsupported template is a
            // refusal to name, not a generator fault that stops the run.
            var emitted = method?.Invoke(null, new object?[] { operation.Template, literals });
            return emitted as SyntaxNode;
        }
        catch (TargetInvocationException failure)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteEmitFailed,
                    operation.Invocation,
                    operation.StubMethodName,
                    "the rewriter threw: " + failure.InnerException?.Message
                )
            );
            return null;
        }
    }

    // The ready-made pair's rewriters, resolved by the name the stub attributes.
    // The invocation's source and the type name the loaded wrapper carries.
    private readonly record struct InvokeWrapper(string Source, string TypeName);

    // A keyword name such as @switch is a legal rewriter, so the emitted call
    // escapes it or the wrapper does not parse.
    private static string RewriterCall(string container, string rewriterName)
    {
        var keyword =
            SyntaxFacts.GetKeywordKind(rewriterName) != SyntaxKind.None ? "@" : string.Empty;
        return container + "." + keyword + rewriterName + "(template, values);";
    }

    private const string InvokeSignature =
        "public static object Invoke("
        + "global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template, "
        + "global::System.Collections.Immutable.ImmutableArray<global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax> values) => ";

    private static InvokeWrapper FlatInvokeWrapper(string container, RewriteOperation operation)
    {
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated />");
        builder.AppendLine("internal static class Wrapper_RewriteInvoke");
        builder.AppendLine("{");
        builder.AppendLine(
            "    " + InvokeSignature + RewriterCall(container, operation.RewriterName)
        );
        builder.AppendLine("}");
        return new InvokeWrapper(builder.ToString(), "Wrapper_RewriteInvoke");
    }

    // Nesting the wrapper in the rewriter's own chain is what puts a private
    // nested type's members in reach of the call.
    private static InvokeWrapper NestedInvokeWrapper(
        string container,
        RewriteOperation operation,
        TypeDeclarationSyntax declaration
    )
    {
        var containerNamespace = ContainerNamespaceOf(declaration);
        var chain = ContainerChain(declaration);
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated />");
        Renderer.ContainerHeaderParts(builder, containerNamespace, chain, string.Empty);
        var indent = Renderer.MemberIndent(containerNamespace, chain);
        builder.AppendLine();
        builder.Append(indent).AppendLine("internal static class Wrapper_RewriteInvoke");
        builder.Append(indent).AppendLine("{");
        builder
            .Append(indent)
            .AppendLine("    " + InvokeSignature + RewriterCall(container, operation.RewriterName));
        builder.Append(indent).AppendLine("}");
        Renderer.ContainerFooterParts(builder, containerNamespace, chain);

        var typeName =
            (containerNamespace.Length > 0 ? containerNamespace + "." : string.Empty)
            + string.Join("+", chain.Select(level => level.Name))
            + "+Wrapper_RewriteInvoke";

        return new InvokeWrapper(builder.ToString(), typeName);
    }

    private static SyntaxNode? InvokeBuiltIn(
        RewriteOperation operation,
        ImmutableArray<ExpressionSyntax> literals,
        List<GenerationError> errors
    )
    {
        var emitted = Rewriters.Invoke(operation.RewriterName, operation.Template, literals);

        if (emitted is null)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.RewriteLinkBroken,
                    operation.Invocation,
                    operation.StubMethodName,
                    "the named rewriter is not a built-in",
                    operation.RewriterName
                )
            );
        }

        return emitted;
    }

    private static string? TemplateParameterName(LambdaExpressionSyntax lambda) =>
        lambda switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.Text,
            ParenthesizedLambdaExpressionSyntax parenthesized
                when parenthesized.ParameterList.Parameters.Count == 1 => parenthesized
                .ParameterList
                .Parameters[0]
                .Identifier
                .Text,
            _ => null,
        };

    private static ISymbol? LambdaParameterSymbol(
        LambdaExpressionSyntax lambda,
        SemanticModel model
    ) =>
        lambda switch
        {
            SimpleLambdaExpressionSyntax simple => model.GetDeclaredSymbol(simple.Parameter),
            ParenthesizedLambdaExpressionSyntax parenthesized
                when parenthesized.ParameterList.Parameters.Count == 1 => model.GetDeclaredSymbol(
                parenthesized.ParameterList.Parameters[0]
            ),
            _ => null,
        };

    // The frozen value becomes source at the template's parameter position. The
    // parenthesized wrap keeps tuple and collection literals intact; the parse
    // diagnostics are the refusal, not a guess.
    private static ExpressionSyntax? ParseElement(
        string text,
        string stubMethodName,
        SyntaxNode location,
        List<GenerationError> errors
    )
    {
        var parsed = SyntaxFactory.ParseExpression("(" + text + ")");
        if (parsed is ParenthesizedExpressionSyntax parenthesized && !parsed.ContainsDiagnostics)
        {
            // Member access, invocation and indexers bind tighter than unary
            // minus and binary operators: keep the wrap unless the entry is a
            // plain literal, which binds tightest of all.
            return parenthesized.Expression is LiteralExpressionSyntax
                ? parenthesized.Expression
                : parenthesized;
        }

        errors.Add(
            GenerationError.AtFormat(
                Descriptors.RewriteDomainNotIterable,
                location,
                stubMethodName,
                "the frozen value '" + text + "' does not parse as an expression"
            )
        );
        return null;
    }

    private static T SubstituteTemplate<T>(
        T template,
        string parameterName,
        ISymbol? parameterSymbol,
        SemanticModel model,
        ExpressionSyntax literal
    )
        where T : SyntaxNode
    {
        var substituter = new TemplateSubstituter(parameterName, parameterSymbol, model, literal);
        return (T)substituter.Visit(template)!;
    }

    private sealed class TemplateSubstituter : CSharpSyntaxRewriter
    {
        private readonly string parameterName;
        private readonly ISymbol? parameterSymbol;
        private readonly SemanticModel model;
        private readonly ExpressionSyntax literal;

        public TemplateSubstituter(
            string parameterName,
            ISymbol? parameterSymbol,
            SemanticModel model,
            ExpressionSyntax literal
        )
        {
            this.parameterName = parameterName;
            this.parameterSymbol = parameterSymbol;
            this.model = model;
            this.literal = literal;
        }

        public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
        {
            var matches = parameterSymbol is not null
                ? SymbolEqualityComparer.Default.Equals(
                    model.GetSymbolInfo(node).Symbol,
                    parameterSymbol
                )
                : string.Equals(node.Identifier.Text, parameterName, StringComparison.Ordinal);
            return matches ? literal.WithTriviaFrom(node) : base.VisitIdentifierName(node) ?? node;
        }
    }

    #endregion

    #region Folding and rendering

    private static ImmutableArray<Invocation> FoldInvocations(
        Compilation compilation,
        SyntaxTree foldTree,
        CancellationToken cancellationToken
    )
    {
        // The fold tree is a parsed copy of the rendered file, so it is not part
        // of the compilation; the model binds through a compilation that carries
        // it, with the same references the host uses.
        var model = compilation.AddSyntaxTrees(foldTree).GetSemanticModel(foldTree);
        var folded = new List<Invocation>();
        foreach (
            var invocation in foldTree
                .GetRoot(cancellationToken)
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
        )
        {
            var method = model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
            if (method is null || !HasCompileTimeAttribute(method))
            {
                continue;
            }

            var (argumentExpressions, invalidArgument) = ReadArguments(
                invocation,
                model,
                cancellationToken
            );
            var (intercepts, notInterceptable) = ReadIntercepts(
                invocation,
                model,
                cancellationToken
            );
            folded.Add(
                new Invocation(
                    MethodKey(method),
                    argumentExpressions,
                    intercepts,
                    foldTree,
                    invocation.Span,
                    invalidArgument,
                    notInterceptable
                )
            );
        }

        return folded.ToImmutableArray();
    }

    // The carrier intercepts every call site of the containing method, so its
    // callers see the rewritten body. A reference that is not a direct call -
    // a method group, a delegate - captures the method, not the call site, and
    // is reported instead of left to run the stub silently.
    private static ImmutableArray<GenerationError> UninterceptableReferences(
        Compilation compilation,
        IMethodSymbol? containing,
        string containingMethodName,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<GenerationError>();
        if (containing is null)
        {
            return errors.ToImmutableArray();
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes())
            {
                if (
                    node
                    is not IdentifierNameSyntax
                        and not MemberAccessExpressionSyntax
                        and not GenericNameSyntax
                )
                {
                    continue;
                }

                var symbol = model.GetSymbolInfo(node, cancellationToken).Symbol as IMethodSymbol;
                // A constructed reference (Run<int>) binds to its declaration
                // through the original definition.
                if (
                    symbol is null
                    || !SymbolEqualityComparer.Default.Equals(
                        symbol.OriginalDefinition,
                        containing.OriginalDefinition
                    )
                )
                {
                    continue;
                }

                // Walk to the statement boundary: an invocation of the method
                // is a call site the carrier intercepts, and a nameof is a
                // name, not a call. Anything else is a reference.
                var isCallOrNameof = false;
                for (
                    var current = node.Parent;
                    current is not null
                        && current is not StatementSyntax
                        && current is not MemberDeclarationSyntax;
                    current = current.Parent
                )
                {
                    if (current is InvocationExpressionSyntax invocation)
                    {
                        var invocationSymbol = model
                            .GetSymbolInfo(invocation, cancellationToken)
                            .Symbol;
                        if (
                            invocationSymbol is IMethodSymbol invocationMethod
                            && SymbolEqualityComparer.Default.Equals(
                                invocationMethod.OriginalDefinition,
                                containing.OriginalDefinition
                            )
                            // Only the invocation's target is the call: the
                            // second Run in Run(Run) is a method-group capture,
                            // not a call.
                            && (
                                ReferenceEquals(invocation.Expression, node)
                                || (
                                    invocation.Expression is MemberAccessExpressionSyntax member
                                    && ReferenceEquals(member.Name, node)
                                )
                            )
                        )
                        {
                            isCallOrNameof = true;
                            break;
                        }

                        // nameof parses as an invocation of the identifier
                        // 'nameof'; a name of the method is not a call.
                        if (
                            invocationSymbol is null
                            && invocation.Expression is IdentifierNameSyntax nameofIdentifier
                            && string.Equals(
                                nameofIdentifier.Identifier.Text,
                                "nameof",
                                StringComparison.Ordinal
                            )
                        )
                        {
                            isCallOrNameof = true;
                            break;
                        }
                    }
                }

                if (isCallOrNameof)
                {
                    continue;
                }

                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.RewriteReferenceNotInterceptable,
                        node,
                        node.ToString(),
                        containingMethodName
                    )
                );
            }
        }

        return errors.ToImmutableArray();
    }

    // The carrier intercepts every call site of the containing method, so its
    // callers see the rewritten body. A call site Roslyn cannot intercept keeps
    // running the original method - silence there is the compiler's business.
    private static ImmutableArray<string> ContainingCallSiteAttributes(
        Compilation compilation,
        IMethodSymbol? containing,
        CancellationToken cancellationToken
    )
    {
        if (containing is null)
        {
            return ImmutableArray<string>.Empty;
        }

        var attributes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (
                var invocation in tree.GetRoot(cancellationToken)
                    .DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
            )
            {
                // The call site binds the reduced symbol (Run<int>); the carrier
                // re-declares the open method. The original definition is the
                // identity both sides share.
                var symbol =
                    model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
                if (
                    symbol is null
                    || !SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, containing)
                )
                {
                    continue;
                }

                try
                {
                    var location = model.GetInterceptableLocation(invocation, cancellationToken);
                    if (location is not null)
                    {
                        attributes.Add(location.GetInterceptsLocationAttributeSyntax().ToString());
                    }
                }
                catch (Exception)
                {
                    // The call site is not interceptable here; it runs the original.
                    _ = 0;
                }
            }
        }

        return attributes.ToImmutableArray();
    }

    // Global usings belong to the whole compilation, so the generated files
    // see them without a copy; copying them would duplicate the declaration.
    private static ImmutableArray<string> CollectUsings(
        SyntaxTree tree,
        CancellationToken cancellationToken
    )
    {
        var root = (CompilationUnitSyntax)tree.GetRoot(cancellationToken);
        var usings = new List<string>();
        foreach (var usingDirective in root.Usings)
        {
            if (IsGlobalUsing(usingDirective))
            {
                continue;
            }

            usings.Add(usingDirective.ToString());
        }

        foreach (var member in root.Members)
        {
            if (member is NamespaceDeclarationSyntax block)
            {
                foreach (var usingDirective in block.Usings)
                {
                    if (IsGlobalUsing(usingDirective))
                    {
                        continue;
                    }

                    usings.Add(usingDirective.ToString());
                }
            }
        }

        return usings.ToImmutableArray();
    }

    private static bool IsGlobalUsing(UsingDirectiveSyntax usingDirective) =>
        !usingDirective.GlobalKeyword.IsKind(SyntaxKind.None);

    private static void RenderRewrites(
        SourceProductionContext context,
        ImmutableArray<RewritePlan> plans,
        HintNameRegistry hintNames,
        Dictionary<string, HashSet<string>> carriedByReceiver
    )
    {
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plan in plans)
        {
            var receiverKey = ReceiverKey(plan.ContainerNamespace, plan.Chain);
            var carried = new List<string>();
            foreach (var name in plan.HelperNames)
            {
                // A target file of the same receiver already carries the helper,
                // or an earlier rewrite plan does; the duplicate would not merge.
                if (
                    carriedByReceiver.TryGetValue(receiverKey, out var byTargets)
                    && byTargets.Contains(name)
                )
                {
                    continue;
                }

                if (!assigned.Add(receiverKey + "|" + name))
                {
                    continue;
                }

                carried.Add(name);
            }

            var source = Renderer.Render(plan, carried.ToImmutableArray());
            var hintName =
                Renderer.SafeName(plan.Chain[plan.Chain.Count - 1].Name)
                + "."
                + Renderer.SafeName(plan.MemberName)
                + ".Rewrite.g.cs";
            context.AddSourceOrReport(hintNames, hintName, source, plan.LocationNode);
        }
    }

    #endregion
}
