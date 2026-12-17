# AUGUR002 - The method is generic

**Severity:** error - the build fails.

Augur freezes a value into the call site. A generic method does not have one value
to freeze; it has one per type argument, and the type argument is often not known
where the method is annotated.

```csharp
using Augur;

public class Table
{
    [CompileTime]
    public static string Header<T>() // AUGUR002
    {
        return typeof(T).Name;
    }
}
```

```text
error AUGUR002: [CompileTime] method 'Header' is generic; Augur supports only non-generic methods in this release
```

## Fix

Write one method per type, and let the caller pick:

```csharp
[CompileTime]
public static string IntHeader() => "int";

[CompileTime]
public static string WidgetHeader() => "Widget";
```

If the type is genuinely unknown at compile time, the value is not compile-time
data and the method should stay a normal one.

## See also

- [Prior art](../articles/prior-art.md) - how other generators handle generics
