# AUGUR022 - The target has no call site to intercept

**Severity:** warning - the build succeeds, and the method runs at runtime.

```text
warning AUGUR022: [CompileTime] method 'Answer' has no call site Augur can
intercept, so nothing is frozen from it. Either the method is never called, or no
call matched the declaration Augur collected, as with a method declared inside a
generic type.
```

## Why this is a problem

Augur freezes a value by replacing a call. It never rewrites a declaration; it
finds invocations of the annotated method and routes them to an interceptor that
returns the precomputed value.

A method nobody calls has no invocation to replace, so the attribute has no
effect. Before `AUGUR022` the generator said nothing about it, which left authors
looking for a frozen value that was never written.

## When it happens

- **The method is never called.** The declaration is annotated, and no invocation
  of it exists in the compilation.
- **The call does not match the declaration.** A method declared inside a generic
  type is matched by name and parameter list, and an invocation of a constructed
  generic - `Box<int>.Inside(1)` - does not match the open declaration the
  generator collected. Nothing is frozen, and the warning says so.

A call that Roslyn itself cannot intercept gets
[AUGUR010](AUGUR010.md) instead. `AUGUR022` is about a target with no call site at
all.

## Fix

Call it. If the method is only there to support something else, annotate the
method the compiler actually calls.

```csharp
[CompileTime]
public static int Answer() => 42;

public static void Main()
{
    Console.WriteLine(Answer());   // the call Augur can intercept
}
```

A target inside a generic type cannot be frozen today. Move it to a non-generic
type.

## See also

- [AUGUR010](AUGUR010.md) - the call could not be intercepted
- [AUGUR021](AUGUR021.md) - the target is a local function
- [Limitations](../articles/limitations.md) - targets inside generic types
