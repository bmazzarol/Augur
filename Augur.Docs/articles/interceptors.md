# Interceptors

Augur relies on C# 12 interceptors, so its behaviour depends on how the
compiler is configured.

## Opt in to the namespace

Interceptors only apply to methods in namespaces the compiler has opted in.
The interceptor Augur generates is a partial part of the receiver's own type,
so it lives in the receiver's namespace, and that namespace is the one that has
to be opted in:

```xml
<PropertyGroup>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>
</PropertyGroup>
```

Without it, compilation succeeds but calls fall through to the original
methods at runtime. Nothing crashes, but nothing is frozen either.

## The receiver has to be partial

The generated interceptor is a part of the receiver's containing type, so
every level of the containing chain has to carry the `partial` modifier, or the
generated part has nothing to merge with and the compiler reports `CS0260`
(`AUGUR025` in Augur's words). A receiver in the global namespace can never
carry an interceptor - C# refuses one there (`AUGUR024`).

```csharp
namespace Cases;

public static partial class Calculator // partial, in an opted-in namespace
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}
```

## One interceptor per call site

Every distinct call gets its own interceptor. This means the same method can
be frozen with different arguments in different places:

```csharp
[CompileTime]
static string Greeting(string name) => $"Hello, {name}!";

Console.WriteLine(Greeting("Ada"));   // Hello, Ada!
Console.WriteLine(Greeting("Grace")); // Hello, Grace!
```

Both calls are intercepted. Each one points at a different frozen value.

## Optional and ref parameters

Interceptors mirror the original signature, including default values and `ref`
parameters. You write the call as normal; the interceptor has the same shape.

## Detecting a silent fallback

The compiler does not expose which namespaces are enabled to the generator,
so Augur cannot warn you when the opt-in property is missing. If a call that
should be frozen still runs at runtime, check that `InterceptorsNamespaces`
includes the receiver's namespace.

## See also

- [How it works](how-it-works.md)
- [Diagnostics](../rules/index.md)
