# AUGUR005 - An argument is not a constant

**Severity:** warning - the build succeeds and the call runs at runtime.

Augur runs the method in the compiler process. The compiler knows the literals in
your source, but it cannot know the value of a variable, so an argument built from
one has no value to freeze. The call site is left alone and the original method
answers it.

```csharp
using Augur;

var rows = GetRowCount();          // decided at runtime
var table = Table[rows];           // AUGUR005
```

```text
warning AUGUR005: Argument 'rows' of [CompileTime] method 'Table' is not a constant expression, so this call runs at runtime instead. Augur can only evaluate literals and expressions of literals, consts and enum members.
```

Anything that reaches a local, a parameter or a non-const field is not frozen:

```csharp
Table[3 + 4];              // fine - literals only
const int size = 8;
Table[size];               // fine - a constant
Table[SizeHint];           // fine - an enum member
Table[config.Rows];        // not frozen - a field
Table[list.Count];         // not frozen - a runtime value
```

Calls inside the target's own body are never reported: a recursive call there is
part of the frozen computation, not an independent call site.

A method with a domain is the exception. A domain is evaluated across its whole
range during the build, so a call with an argument the compiler does not know is
intercepted with a table lookup instead of reported here:

```csharp
Console.WriteLine(Text.Pad(GetRowCount())); // intercepted, no AUGUR005

public static class Text
{
    [CompileTime(0, 255)]
    public static string Pad(int n) => new string('0', n);
}
```

See [AUGUR011](AUGUR011.md) for what makes a domain usable.

## Fix

Nothing breaks, but the call is not frozen. To freeze it, make the argument
constant:

```csharp
const int rows = 12;
var table = Table[rows];   // frozen to 12
```

Or give the method a domain so the table answers the call. If the call should
stay dynamic forever, use an ordinary method instead and drop the attribute from
the call path.

## See also

- [Limitations](../articles/limitations.md) - why the arguments have to be constant
- [AUGUR011](AUGUR011.md) - domains, which do accept runtime arguments
