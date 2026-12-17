# Augur

![Augur](images/augur-icon.png)

**Run C# at compile time, ship the frozen result.**

A source generator that executes `[CompileTime]` methods during the build and rewrites every call site with the value they returned, using C# 12 interceptors, so the work happens once in the compiler instead of at runtime.

```shell
dotnet add package Augur
```

## Why this exists

Some values are known before the program ever runs: lookup tables, generated
string literals, formatted prompts, fixed configuration. Computing them at
runtime costs time every process start, and keeping them in source by hand is
error prone.

Augur computes them once, at compile time, and bakes the answer into your
binary.

## The thirty-second version

```csharp
using Augur;

[CompileTime]
static int Add(int a, int b) => a + b;

Console.WriteLine(Add(2, 3)); // prints 5
```

`Add` runs while the compiler is building the project. In the compiled binary,
`Add(2, 3)` is replaced by an interceptor that returns `5`. The original method
is never called.

For that replacement to apply, your project must opt in to Augur interceptors:

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>
```

## See also

- [Getting started](articles/getting-started.md)
- [How it works](articles/how-it-works.md)
- [Diagnostics](rules/index.md) - every code, one page each
- [Prior art](articles/prior-art.md)
