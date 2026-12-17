# AUGUR008 - The result could not be serialized

**Severity:** error - the build fails.

The method ran, but Augur could not turn the returned value back into C# source.

The type check that runs first ([AUGUR003](AUGUR003.md)) catches almost everything
that cannot be written as a literal, so AUGUR008 is the net left for what slips
through. It means the value produced at compile time has no literal form the
serializer knows.

```text
error AUGUR008: Augur could not serialize the result of [CompileTime] method 'Lookup': Cannot serialize a value of type 'System.Object' into C# source
```

The message names the method and the type that could not be written.

## Fix

Return a concrete, serializable type. A method declared to return a supported type
but returning something else at runtime is the usual cause:

```csharp
[CompileTime]
public static int Lookup(string key)
{
    return key == "x" ? 1 : 0;
}
```

If your method returns a supported type and AUGUR008 still appears, the value shape
is worth reporting:

[https://github.com/bmazzarol/Augur/issues](https://github.com/bmazzarol/Augur/issues)

## See also

- [AUGUR003](AUGUR003.md) - the return type check
- [AUGUR004](AUGUR004.md) - a frozen value that is too large to emit
