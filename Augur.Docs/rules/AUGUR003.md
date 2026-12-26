# AUGUR003 - The return type cannot be serialized

**Severity:** error - the build fails.

Augur runs the method in the compiler and writes the result back into your source
as a literal. It can write primitives, `string`, `char`, `null`, enums, and
collections of those. Anything else has no literal form it can trust.

```csharp
using Augur;

[CompileTime]
public static DateTime Now()
{
    return DateTime.UtcNow; // AUGUR003
}
```

```text
error AUGUR003: [CompileTime] method 'Now' returns 'System.DateTime' which cannot be serialized to C# source. Supported types are the primitives, string, char, enums and collections of them.
```

## Supported return types

| Kind | Examples |
| --- | --- |
| Numeric | `int`, `long`, `short`, `byte`, `double`, `float`, `decimal` |
| Text | `string`, `char` |
| Logic | `bool` |
| Enum | `Mode`, `DayOfWeek`, `[Flags] Access` |
| Nullable | `int?`, `string?`, `Mode?` |
| Collections | `List<int>`, `IReadOnlyList<string>`, `Dictionary<string, int>` |

The element type of a collection has to be supported too, so
`List<DateTime>` is refused as well.

## Fix

Return something the compiler can write down. A `DateTime` becomes a string:

```csharp
[CompileTime]
public static string BuildStamp() => "2026-08-14T00:00:00Z";
```

## See also

- [AUGUR004](AUGUR004.md) - a frozen value that is too large to emit
- [AUGUR008](AUGUR008.md) - a type that passes the check but fails to serialize
