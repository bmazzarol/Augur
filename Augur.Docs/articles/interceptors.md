# Interceptors

Augur relies on C# 12 interceptors, so its behaviour depends on how the
compiler is configured.

## Opt in to the namespace

Interceptors only apply to methods in namespaces the compiler has opted in.
The Augur package enables `Augur.Interceptors` through `build/Augur.props`,
which is imported automatically by the package.

If you reference the generator directly, add the property:

```xml
<PropertyGroup>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>
</PropertyGroup>
```

Without it, compilation succeeds but calls fall through to the original
methods at runtime. Nothing crashes, but nothing is frozen either.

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
should be frozen still runs at runtime, check that
`InterceptorsNamespaces` includes `Augur.Interceptors`.

## See also

- [How it works](how-it-works.md)
- [Diagnostics](../rules/index.md)
