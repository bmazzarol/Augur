# AUGUR033 - A reference to the rewritten method cannot be intercepted

**Severity:** warning - the reference runs the original method and its stub body.

The carrier replaces direct calls: an interceptor sits at each call site of the
rewritten method in the current compilation. A reference that is not a direct
call - a method group assigned to a delegate, a lambda capturing the method -
captures the method itself, not a call site, so the original method and its
empty stub run, and nothing about the rewrite reaches the caller.

```text
warning AUGUR033: Reference 'Program.Run' to rewritten method 'Run' cannot be
intercepted: the carrier replaces direct calls, so this reference runs the
original method - and its stub body. Call the method directly to get the
rewritten body.
```

## Fix

Call the method directly where the rewritten body matters. A delegate that
must keep working is fine - it just runs the original - and the warning says so
rather than leaving the output surprising.

```csharp
namespace Cases;

public static partial class Program
{
    public static void Use()
    {
        Program.Run(); // the rewritten body
        Action run = Program.Run;
        run();         // the original: warned about, not refused
    }
}
```

Calls from another assembly and calls made from inside a generated body are
the same story: their call sites are not in the source the generator reads, so
they fall through to the original quietly.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - which
  calls reach the rewritten body
- [AUGUR030](AUGUR030.md) - the containing method cannot carry the rewrite
