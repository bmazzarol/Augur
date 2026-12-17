# AUGUR004 - The method returns an array

**Severity:** error - the build fails.

An array is mutable. If Augur froze `new[] { 1, 2, 3 }` into every call site, each
call would share one static array, and a caller that wrote to it would change the
value every other caller sees. A frozen value has to stay frozen.

```csharp
using Augur;

[CompileTime]
public static int[] Range(int count)
{
    var values = new int[count];
    for (var i = 0; i < count; i++)
    {
        values[i] = i;
    }

    return values; // AUGUR004
}
```

```text
error AUGUR004: [CompileTime] method 'Range' returns an array 'System.Int32[]'. Arrays are mutable; return IReadOnlyList<T> instead.
```

## Fix

Return a list:

```csharp
[CompileTime]
public static List<int> Range(int count)
{
    var values = new List<int>();
    for (var i = 0; i < count; i++)
    {
        values.Add(i);
    }

    return values;
}
```

The list is written into the generated file as a literal:

```csharp
private static readonly List<int> _compileTime_0 = new global::System.Collections.Generic.List<int> { 0, 1, 2, 3, 4 };
```

One list per distinct argument list is shared by every call site with those
arguments, so the returned collection is still a list you can modify. Treat it as
read-only, or return an `IReadOnlyList<T>` and document that the elements are not
meant to change.

The point of the rule is the array itself: a frozen `int[]` looks like a constant
but behaves like a global mutable buffer.

## See also

- [How it works](../articles/how-it-works.md) - what the generated call site looks like
