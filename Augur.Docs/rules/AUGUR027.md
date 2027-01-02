# AUGUR027 - The rewrite link is broken

**Severity:** error - the stub's call sites are not rewritten, and the build fails.

`[CompileTimeRewrite]` draws a link: the attributed parameter marks the stub,
and the attribute's argument names the rewriter. The link is broken when the
stub is not static, when the attribute is not on the stub's first parameter,
when the stub does not take exactly the domain and template parameters, when
the attribute names no rewriter, or when the named rewriter does not resolve to
a static method on the stub's containing type.

```text
error AUGUR027: [CompileTimeRewrite] on stub 'Unroll' does not link to a
rewrite: 'Ghost' does not resolve to a static method the rewrite can invoke.
The stub must be static, the attribute must sit on its first parameter, and
'Ghost' must resolve to a static method the rewrite can invoke on the stub's
containing type.
```

## Fix

Make the stub static, keep the attribute on its first parameter, and declare
the rewriter next to the stub: static, at least internal, and named by the
attribute. A stub takes exactly two parameters - the domain and the template.

```csharp
namespace Cases;

public static partial class Program
{
    static void Unroll<T>(
        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
        Action<T> syntax
    ) { }

    internal static BlockSyntax UnrollLoop(
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> values
    ) => Unrolls.UnrollLoop(template, values);
}
```

The trigger carries no logic - it marks that the stub's call sites unfold at
compile time. A trigger with a body, or one that is not private and static, is
a stub waiting for a rewrite that never resolves.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the
  capability and its rules
- [AUGUR032](AUGUR032.md) - the stub is never called
