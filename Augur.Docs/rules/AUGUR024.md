# AUGUR024 - The receiver is in the global namespace

**Severity:** error - the method is not frozen, and the build fails.

Augur emits the interceptor as a partial part of the receiver's containing
type, in that type's namespace. C# refuses an interceptor in the global
namespace (CS9206), so a receiver declared outside any namespace can never
carry one.

```text
error AUGUR024: [CompileTime] method 'Add' cannot be frozen because its
containing type is in the global namespace. An interceptor cannot be declared
in the global namespace, so move the type into a namespace and add that
namespace to InterceptorsNamespaces.
```

## Fix

Move the type into a namespace, and opt that namespace in:

```csharp
namespace Cases;

public static partial class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}
```

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>
```

## See also

- [AUGUR025](AUGUR025.md) - the containing type has to be partial
- [Interceptors](../articles/interceptors.md) - the namespace opt in
