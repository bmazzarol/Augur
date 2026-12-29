# AUGUR021 - The target is a local function

**Severity:** error - the method is not frozen, and the build fails.

```text
error AUGUR021: [CompileTime] local function 'Twice' cannot be frozen. Roslyn
intercepts calls to methods declared on a type, and a function declared inside a
statement has no call site a generator can rewrite. Declare it on a type instead.
```

## Why this is a problem

Augur freezes a value by generating an interceptor method and pointing the call at
it. Interceptors are ordinary member methods of a type; that is a rule of the
feature, not of Augur.

A local function is a statement inside a method body. It has no type that contains
it, no callable declaration the compiler can rewrite, and nothing for a generated
interceptor to attach to. So the attribute on it means nothing.

Before `AUGUR021` the generator collected nothing and reported nothing. The build
succeeded, the method ran, and the author looked for a frozen value that was never
written. Silence is the bug this diagnostic exists to remove.

## Fix

Put the declaration on a type.

```csharp
public static class Calc
{
    [CompileTime]
    public static int Twice(int x) => x * 2;   // frozen
}
```

If the function only exists to keep a name local, that is fine - move it out and
let Augur see it. There is no way to freeze a function that lives inside a
statement.

## See also

- [AUGUR026](AUGUR026.md) - the instance target has no accessible parameterless constructor
- [AUGUR022](AUGUR022.md) - the target has no call site to intercept
