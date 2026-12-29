# Prior art

Augur is not the first generator to run C# during a build.
[Comptime](https://github.com/sebastienros/comptime) by Sébastien Ros does
almost exactly this, and Augur was written after reading it. If you want the
idea explained by the people who blazed the trail, start there.

The concept is older than either project: Zig has had a `comptime` keyword for
years, where any expression can be evaluated during compilation. C# has no such
keyword, so the trick has to be smuggled in through a source generator plus
C# 12 interceptors. Both Comptime and Augur use that same route.

## What Comptime does

You mark a static method with `[Comptime]`. The generator finds every call
site, executes the method inside the compiler, serializes the result back to
C#, and emits an interceptor that returns that value.

```csharp
using Comptime;

public static partial class Math
{
    [Comptime]
    public static long Factorial(int n)
    {
        long result = 1;
        for (int i = 2; i <= n; i++) result *= i;
        return result;
    }
}

var fact = Math.Factorial(5); // compiled to 120
```

Arguments must be constant expressions, and each unique argument set gets its
own frozen value. That is the same contract Augur uses.

## Where the two differ

| | Comptime | Augur |
| --- | --- | --- |
| Attribute | `[Comptime]` | `[CompileTime]` |
| Generic methods | Supported | Rejected with `AUGUR002` |
| Where interceptors live | The namespace of the annotated class | A partial part of the receiver's own type, in its namespace |
| Namespace opt-in | You add it yourself | You add the receiver's namespace to `InterceptorsNamespaces` |
| Instance methods | Static methods only | Static and instance methods freeze |
| Bringing in extra source | `IncludeFiles`, `IncludeUsings`, `IncludeGenerators` | Compiles the project you are already building |
| Diagnostic codes | `COMPTIME001` … `COMPTIME012` | `AUGUR002` … `AUGUR026` |
| Array return types | Rejected | Frozen as per-call literals |
| Maturity | `0.1.0-beta.2` on NuGet | `0.1.0-beta.1`, not published yet |

Comptime is further along. It handles generic methods, and its `Include*`
attributes let you hand the compile-time evaluation extra files and usings that
are not part of the project being built. If you need those, use Comptime.

Augur's differences are mostly about how failures and configuration feel:

- The interceptor is a partial part of the receiver's own type, so it sees
  exactly what the receiver sees and lands next to the code it freezes.
- Instance methods freeze too: Augur constructs the receiver in the compiler
  and runs the method on a fresh instance.
- Diagnostics go through
  [Firebreak](https://bmazzarol.github.io/Firebreak/), so a bad declaration is
  reported against the code that caused it instead of surfacing as `AD0001`.

## Read both

- [Comptime on GitHub](https://github.com/sebastienros/comptime)
- [Comptime on NuGet](https://www.nuget.org/packages/Comptime)
- [The C# 12 interceptors feature](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-version-history#c-version-12)
  that both generators depend on

## See also

- [How it works](how-it-works.md)
- [Interceptors](interceptors.md)
- [Limitations](limitations.md)
