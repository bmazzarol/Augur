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

namespace Cases;

public static partial class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}

Console.WriteLine(Calculator.Add(2, 3)); // prints 5
```

`Add` runs while the compiler is building the project. In the compiled binary,
`Add(2, 3)` is replaced by an interceptor that returns `5`. The original method
is never called.

For that replacement to apply, two things are required: the receiver type must
be `partial`, and its namespace must be opted in to interceptors:

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>
```

The package ships that opt-in for every namespace it needs; with a
`ProjectReference` instead, add the line for the receiver's namespace yourself.

## See also

- [Getting started](articles/getting-started.md)
- [How it works](articles/how-it-works.md)
- [Diagnostics](rules/index.md) - every code, one page each
- [Prior art](articles/prior-art.md)
