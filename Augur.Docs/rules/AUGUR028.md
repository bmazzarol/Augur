# AUGUR028 - The rewrite domain is not iterable

**Severity:** error - the call site is not rewritten, and the build fails.

A rewrite unfolds one template application per value in a frozen domain. The
domain is the stub's first parameter: its type must be a collection, and the
call site's domain argument must be a zero-argument `[CompileTime]` method call
or a `static readonly` field whose value Augur can iterate and write back as
literals in the compiler.

```text
error AUGUR028: [CompileTimeRewrite] stub 'Unroll' cannot unfold this call
site: the domain argument is not a [CompileTime] method call or a static
readonly field. The first parameter must be a collection type, the domain
argument must be a zero-argument [CompileTime] method call or a static readonly
field, and the frozen value must be iterable.
```

## Fix

Freeze the domain with `[CompileTime]`, or hold it in a `static readonly`
field:

```csharp
namespace Cases;

public static partial class Program
{
    [CompileTime]
    public static int[] Seeds() => [1, 2, 3];

    public static void Run()
    {
        Unroll(Seeds(), value => total += value); // frozen
        Unroll(seeds, value => total += value);   // a local: not frozen
    }
}
```

A local array is runtime data; the rewrite has nothing frozen to unfold over.
An element that cannot be serialized to C# source, or a frozen value too large
to emit, is reported by the same code.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the
  capability and its rules
- [AUGUR011](AUGUR011.md) - the frozen domain of a `[CompileTime]` method
