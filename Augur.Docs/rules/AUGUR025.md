# AUGUR025 - The containing type must be partial

**Severity:** error - the method is not frozen, and the build fails.

Augur emits the interceptor as a partial part of the receiver's containing
type. A part without a matching partial declaration is an error (CS0260), so
every level of the containing chain has to carry the `partial` modifier.

```text
error AUGUR025: [CompileTime] method 'Add' cannot be frozen because
'Calculator' is not declared partial. Augur emits the interceptor as a part of
the containing type, and a part without a matching partial declaration is an
error.
```

The diagnostic names the first level of the chain that is not partial, so a
receiver nested inside a non-partial outer type is reported against the outer
type.

## Fix

Add `partial` to the receiver and to every type that contains it:

```csharp
namespace Cases;

public static partial class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}
```

The user's declaration and the generated part then merge: the frozen field and
the interceptor live on the same type you declared.

## See also

- [AUGUR024](AUGUR024.md) - the receiver has to be in a namespace
- [Interceptors](../articles/interceptors.md) - how the generated part works
