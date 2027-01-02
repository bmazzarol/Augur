# AUGUR029 - The rewrite has no template

**Severity:** error - the call site is not rewritten, and the build fails.

The template is cloned once per frozen value, and the delegate type tells the
generator which syntax node it carries: `Action<T>` takes statements on a void
stub, `Func<T, N>` takes expressions on a value-returning stub. There is no
template when the stub's last parameter is neither delegate shape, when the
return type does not pair with the shape, or when the call site passes anything
but a lambda.

```text
error AUGUR029: [CompileTimeRewrite] stub 'Unroll' cannot unfold this call
site: the template argument is not a lambda. The stub's template parameter must
be Action<T> (a void stub, unfolded into statements) or Func<T, N>
(a value-returning stub, unfolded into a collection expression), and the call
site must pass a lambda for it.
```

## Fix

Pass a lambda, and keep the stub's return type paired with the delegate:

```csharp
namespace Cases;

public static partial class Program
{
    static void Unroll<T>(
        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
        Action<T> syntax
    ) { }

    static void UnrollLoop() { }

    public static void Run()
    {
        Unroll(Seeds(), value => total += value); // a lambda
        Unroll(Seeds(), AddValue);                // a method group: not a lambda
    }
}
```

A void stub unfolds into statements; a value-returning stub unfolds into a
collection expression. Swapping the two leaves the call site without a shape to
unfold into.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the two
  template shapes and their worked examples
- [AUGUR030](AUGUR030.md) - the containing method cannot carry the rewrite
