# AUGUR001 - The method is not static

**Severity:** error - the build fails.

Augur runs the method in the compiler process, before the program exists. There is
no object to construct, so an instance method has nothing to run on.

```csharp
using Augur;

public class Pricing
{
    private readonly int _discount;

    [CompileTime]
    public int Discount(int quantity) // AUGUR001
    {
        return _discount * quantity;
    }
}
```

```text
error AUGUR001: [CompileTime] method 'Discount' must be static because there is no instance to construct at compile time
```

## Fix

Make the method static. Anything the method needs has to come from its arguments:

```csharp
public class Pricing
{
    [CompileTime]
    public static int Discount(int quantity, int rate)
    {
        return rate * quantity;
    }
}
```

A method that reads instance state is doing work that depends on a live object,
which is exactly the work Augur is trying to remove.

## See also

- [How it works](../articles/how-it-works.md) - what the generator does with the method
