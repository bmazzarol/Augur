# AUGUR015 - The target is not accessible from the generated code

**Severity:** error - the method is not frozen, and the build fails.

Augur writes two files you never wrote: the interceptor, in namespace
`Augur.Interceptors`, and the throwaway wrapper that runs the method, in
namespace `Augur.Internal.Execution`. Both are ordinary files in your assembly,
so the `[CompileTime]` method has to be reachable from them.

```text
error AUGUR015: [CompileTime] method 'Add' cannot be frozen because
'Calculator.Add' is private. Augur calls the method from namespaces it
generates, so the method and every type that contains it must be public or
internal.
```

The reason names whatever is out of reach, so a target buried in a private nested
type is reported as `'Calculator.Inner' is private` rather than as the method.

Before this diagnostic existed the same declaration failed as `AUGUR006`, with
`CS0122` quoted from a generated file nobody can open.

## When it happens

The method, or any type that contains it, is:

- `private`
- `protected`
- `private protected`
- declared inside a `file` scoped type - `file class Calculator { ... }` is
  visible only in the file that declares it, and the interceptor is another file

The signature is checked as well. A method that is reachable but mentions a type
no generated file can name is reported too.

```csharp
using Augur;

public static class Calculator
{
    // The method is private, so the generated wrapper cannot call it.
    [CompileTime]
    private static int Add(int a, int b) => a + b;
}

// A file scoped type is visible only in the file that declares it, and the
// interceptor is another file.
file static class Inner
{
    [CompileTime]
    public static int Square(int value) => value * value;
}
```

```text
error AUGUR015: [CompileTime] method 'Square' cannot be frozen because
'Inner' is file scoped. Augur calls the method from namespaces it generates, so
the method and every type that contains it must be public or internal.
```

## Fix

Make the method public or internal, and put it in a type the generated code can
name.

```csharp
public static class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;

    [CompileTime]
    internal static int Subtract(int a, int b) => a - b;
}
```

`internal` is fine: Augur's generated files are part of the same assembly, and
they can name an internal type in it.

Helpers the target method calls are not affected. Only the annotated method and
the types in its signature have to be reachable:

```csharp
public static class Calculator
{
    [CompileTime]
    public static int Twice() => Helper() + Helper();

    private static int Helper() => 21;
}
```

## Why Augur cannot just reach in

The wrapper Augur generates is a static class in its own namespace. It is not
nested inside your type, and a source generator cannot add members to a type it
does not own, so it has no way to call a member that is private to your class.

## See also

- [AUGUR006](AUGUR006.md) - the host project did not compile, which is where
  an inaccessible target used to end up
- [Interceptors](../articles/interceptors.md) - the namespace Augur generates
  its interceptors into
