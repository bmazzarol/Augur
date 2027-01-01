# AUGUR003 - The return type cannot be serialized

**Severity:** error - the build fails.

Augur runs the method in the compiler and writes the result back into your source
as a literal. It can write primitives, `string`, `char`, `null`, enums, the date
and time types, types that round-trip through a well-known parse shape, tuples,
structs, record structs, record classes and classes, and collections of those.
Anything else has no literal form it can trust.

```csharp
using Augur;

public readonly record struct Point(int X, int Y);

[CompileTime]
public static Point Origin()
{
    return new Point(0, 0); // frozen as new Point(0, 0)
}
```

A struct or class freezes when its whole state can be written back: public
fields, public settable properties, or a record's backing fields. A member a
literal cannot reproduce - a private field, a get-only property - is named in
the diagnostic:

```csharp
public struct Handle
{
    public int Id;
    public object Tag; // AUGUR003
}
```

```text
error AUGUR003: [CompileTime] method 'Make' returns 'Handle' which cannot be serialized to C# source. Member 'Tag' of type 'object' has no literal form. Supported types are the primitives, string, char, enums, the date and time types, types that round-trip through a well-known parse shape - a static Parse(string) or TryParse, IParsable<TSelf> or IUtf8SpanParsable<TSelf> - tuples, structs, classes and collections of them.
```

## Supported return types

| Kind | Examples |
| --- | --- |
| Numeric | `int`, `long`, `short`, `byte`, `double`, `float`, `decimal` |
| Text | `string`, `char` |
| Logic | `bool` |
| Enum | `Mode`, `DayOfWeek`, `[Flags] Access` |
| Date and time | `DateTime`, `TimeSpan`, `DateOnly`, `TimeOnly`, `DateTimeOffset` |
| Round-trip shapes | `Guid`, `IntPtr`, `Version`, `Rune`, a user struct with `Parse(string)` or `TryParse` |
| Nullable | `int?`, `string?`, `Mode?` |
| Tuples | `(int, string)`, nested tuples |
| Structs | `Vec`, `readonly record struct Point` |
| Classes | a DTO with public settable fields or properties, a record class, or a class whose constructor covers its state |
| Collections | `List<int>`, `IReadOnlyList<string>`, `Dictionary<string, int>` |

The element type of a collection has to be supported too, so `List<Point>` is
refused as well unless `Point` itself freezes.

## How a struct or class is written back

| Shape | Literal form |
| --- | --- |
| Tuple | `(0, "zero")` - the tuple literal the compiler types by the declaration |
| Record struct | `new Point(0, 0)` - a constructor expression |
| Struct with settable fields | `new Vec { X = 1, Y = 2 }` - an object initializer |
| Struct with readonly fields | `new Line(1, 2)` - a constructor expression, plus an initializer for the rest |
| Class | `new Person { Name = "a", Age = 3 }` - an object initializer |
| Record class | `new Contact("alice", "a@example.com")` - a constructor expression |
| Class with no parameterless constructor | `new Order("sku", 2) { Note = "rush" }` - a constructor expression over the head of the state, plus an initializer for the rest |

A class without a parameterless constructor freezes through the longest prefix
of its state a public constructor takes, matched by name; a readonly member
past that prefix is refused, and the diagnostic names it.

## Fix

Return something the compiler can write down. A custom type becomes its parts,
or a string that says the same thing:

```csharp
[CompileTime]
public static string BuildStamp() => "2026-08-14T00:00:00Z";
```

## See also

- [AUGUR004](AUGUR004.md) - a frozen value that is too large to emit
- [AUGUR008](AUGUR008.md) - a type that passes the check but fails to serialize
