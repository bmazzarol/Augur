# Getting Started

Add the package, then mark a static method with `[CompileTime]`.

```shell
dotnet add package Augur
```

The package ships a `build/Augur.props` file that opts your project in to
Augur interceptors. If you attach the generator with a `ProjectReference`
instead of the package, enable the namespace yourself:

```xml
<PropertyGroup>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>
</PropertyGroup>
```

Interceptors need C# 12, which ships with the .NET 8 SDK and later.

## Your first frozen method

```csharp
using Augur;

public static class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}
```

Call it like any other method:

```csharp
Console.WriteLine(Calculator.Add(2, 3)); // prints 5
```

The compiler runs `Add` while building the project. At runtime, `Add(2, 3)` is
answered by a generated interceptor that returns `5`. `Add` itself is never
called.

Each call site is frozen separately, so arguments can differ per call:

```csharp
Console.WriteLine(Calculator.Add(2, 3));   // 5
Console.WriteLine(Calculator.Add(10, 20)); // 30
```

## Methods with no arguments

Nullary methods are the most common fit: tables, strings and settings that are
fixed at build time.

```csharp
using Augur;

Console.WriteLine(Banner.BuildBanner()); // three lines of ten asterisks

public static class Banner
{
    [CompileTime]
    public static string BuildBanner()
    {
        var lines = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            lines.Add(new string('*', 10));
        }

        return string.Join("\n", lines);
    }
}
```

```text
**********
**********
**********
```

## Supported return types

Return values must be writable back into C# source as literals:

- primitives: `bool`, `char`, `byte`, `short`, `int`, `long`, `float`, `double`,
  `decimal` and their unsigned counterparts
- `string`
- enums, frozen to the member name; a value that names no member freezes to a
  cast of its underlying value
- `DateTime` and `TimeSpan`, emitted from their tick count so every digit
  round-trips
- `DateOnly`, `TimeOnly` and `DateTimeOffset`
- nullable primitives, strings and enums
- `List<T>`, `IList<T>`, `IEnumerable<T>` and collections of the types above
- `Dictionary<TKey, TValue>` where both types are supported
- `IReadOnlyList<T>`, `IReadOnlyCollection<T>` and
  `IReadOnlyDictionary<TKey, TValue>`, frozen as collection expressions and
  `ImmutableDictionary` literals respectively, so a caller cannot mutate them
- `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableHashSet<T>` and
  `ImmutableDictionary<TKey, TValue>`, frozen as themselves whatever the body
  built; a compilation without `System.Collections.Immutable` is reported by
  `AUGUR023`

Arrays are supported. A frozen array or list is written into the interceptor
body as a literal rather than into a static, so each call builds its own
instance and a caller who modifies one array does not change anyone else's.

A frozen value that serialises to more than 8192 characters is refused with
`AUGUR004`; past that size the generated file costs more to compile than the
code it replaces. A domain table has its own budget of 65536 characters, because
one table answers every call site in the range.

## Lookup tables for runtime arguments

A method called with arguments the compiler does not know cannot be folded into
a literal. Give it a domain and Augur evaluates it across that domain in the
build, emits the results as a table, and intercepts the call with an indexed
lookup:

```csharp
using Augur;

int lineLength = ReadLineLength();           // runtime data
Console.WriteLine(Calculator.Pad(lineLength)); // a table lookup, not a call

public static class Calculator
{
    [CompileTime(0, 255)]
    public static string Pad(int n) => new string('0', n);
}
```

The table is `max - min + 1` long, so the method has to take exactly one
integral argument. Anything outside the domain falls back to the real method:

```csharp
Console.WriteLine(Calculator.Pad(1000)); // outside 0..255, so Pad is really called
```

A domain is capped at 4096 values. Wider domains are refused with
`AUGUR011` rather than silently slowing the build.

A table is a shared static, so a method whose result can be modified - an array,
a list, a dictionary - is emitted as a `switch` over the domain instead. Each
call then builds its own value, exactly as Augur does for a frozen collection
outside a domain.

## See also

- [How it works](how-it-works.md)
- [Limitations](limitations.md)
- [Diagnostics](../rules/index.md)
