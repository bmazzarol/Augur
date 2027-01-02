# AUGUR030 - The containing method cannot carry the rewrite

**Severity:** error - the call site is not rewritten, and the build fails.

The rewritten body is the containing method re-emitted with the call replaced.
A statement rewrite swaps the call's statement for the unrolled statements, so
the call must be the whole statement of a block-bodied method - and a direct
child of its body: a statement inside an `if` block is a whole statement of the
`if` block, not of the method, and does not qualify. An expression-bodied
method can only carry an expression rewrite, and a rewrite nested inside
another rewrite's template cannot be folded into the precomputed outer
replacement. A call inside a local function has no carrier at all: a function
declared inside a statement is not a member of a type.

```text
error AUGUR030: [CompileTimeRewrite] stub 'Unroll' cannot rewrite its
containing method 'Run': a statement rewrite must be the whole statement of a
block-bodied method. A statement rewrite replaces the call's whole statement,
so the call must sit in a statement position; an expression-bodied method
carries the expression rewrite only.
```

## Fix

Move the statement rewrite into its own statement in a block body:

```csharp
namespace Cases;

public static partial class Program
{
    public static void Run()
    {
        Unroll(Seeds(), value => total += value); // a direct child of the body

        if (condition)
        {
            Unroll(Seeds(), value => total += value); // inside the if block: refused
        }
    }

    public static char[] Table() =>
        UnrollChars(Letters(), c => char.ToUpperInvariant(c)); // expression: fine
}
```

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the carrier
  and the re-emitted body
- [AUGUR029](AUGUR029.md) - the template shapes
