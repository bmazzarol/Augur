# AUGUR026 - The instance target has no accessible parameterless constructor

**Severity:** error - the method is not frozen, and the build fails.

Augur runs an instance method on a fresh receiver it constructs in the compiler
process. The construction happens from namespace `Augur.Internal.Execution`, so
the parameterless constructor has to be public or internal - a struct always
has one.

```text
error AUGUR026: [CompileTime] instance method 'Add' cannot be frozen because
'Calculator' has no accessible parameterless constructor. Augur constructs the
receiver in the compiler to run the method, so the constructor must be callable
from outside the type.
```

## Fix

Give the type a parameterless constructor the compiler can call, or freeze a
static method instead:

```csharp
namespace Cases;

public partial class Calculator
{
    public Calculator() { }

    [CompileTime]
    public int Add(int a, int b) => a + b;
}
```

The constructor's side effects run in the compiler, so the receiver the
wrapper builds is whatever the constructor produces. A method that reads
instance state set after construction is doing work that depends on a live
object, which is exactly the work Augur is trying to remove.

## See also

- [How it works](../articles/how-it-works.md) - what the generator does with
  the method
- [AUGUR015](AUGUR015.md) - the wrapper's accessibility rules
