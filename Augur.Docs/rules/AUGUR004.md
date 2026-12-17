# AUGUR004 - The frozen value is too large to emit

**Severity:** error - the build fails.

Augur writes a frozen value into the generated file as a literal. A small value
is a win. A value that serialises to tens of thousands of characters is not: the
generated file stops being readable, and the compiler spends its time on a
constant nobody is going to benefit from.

```csharp
using Augur;

public static class Table
{
    [CompileTime]
    public static int[] Values()
    {
        var values = new int[4000];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = i;
        }

        return values; // AUGUR004
    }
}

Console.WriteLine(Table.Values().Length);
```

```text
error AUGUR004: [CompileTime] method 'Table' produces a value that serializes to
23043 characters. Augur writes frozen values as literals, and the limit is 8192
characters.
```

## Why a limit at all

A frozen array is written at each call site, so every call gets its own literal
and no two callers share one mutable buffer:

```csharp
private static int[] Range(int count) => new int[] { 0, 1, 2 };
```

That is correct, but it is also source code, and source code has to be readable
and fast to compile. The limit keeps Augur in the range where it is a
optimisation rather than a wall of numbers.

## Fix

Compute the value at runtime, or freeze something smaller:

```csharp
[CompileTime]
public static int[] Header()
{
    return new int[] { 1, 2, 4, 8, 16, 32 };
}
```

If the value genuinely has to be large, generate it with a normal method and let
the JIT do the work. Augur is for the values that are cheap to write down and
expensive to compute.

## See also

- [AUGUR003](AUGUR003.md) - the return type cannot be written as a literal at all
- [Limitations](../articles/limitations.md) - what Augur freezes and what it does not
