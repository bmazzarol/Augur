# AUGUR007 - Compile-time execution threw

**Severity:** error - the build fails.

The method ran in the compiler and threw. Augur reports the exception against the
call site that asked for the value, so you see which arguments produced it.

```csharp
[CompileTime]
public static int Ratio(int total, int parts)
{
    return total / parts;
}

var value = Ratio(10, 0); // AUGUR007
```

```text
error AUGUR007: [CompileTime] method 'Ratio' threw during compile-time execution: Division by zero
```

Each distinct argument list is executed separately, so one bad call does not
invalidate the others.

## Fix

Handle the case the arguments can produce:

```csharp
[CompileTime]
public static int Ratio(int total, int parts)
{
    if (parts == 0)
    {
        return 0;
    }

    return total / parts;
}
```

Code that reads files, talks to the network or depends on the machine the compiler
is running on is worth avoiding. Augur runs on the build machine, which is not the
machine the program runs on.

## See also

- [Limitations](../articles/limitations.md) - side effects at build time
