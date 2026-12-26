# AUGUR018 - An async method cannot be frozen

**Severity:** error - the method is not frozen, and the build fails.

```text
error AUGUR018: [CompileTime] method 'Double' is async, and a frozen method
cannot be async: nothing awaits the task, so the value Augur would freeze is
the state machine, not the result. Keep the method synchronous, or drop the
attribute and let it run at runtime.
```

## Why this is a problem

Augur executes the method in the compiler process and writes the result back as a
literal. An `async` method does not return its result; it returns a state machine,
and the compiler hands that state machine to the caller, which awaits it.

Inside the compiler there is nothing to await. The synchronous prefix of the body
would run, the method would return an `AsyncStateMachineBox`, and the value Augur
would freeze is the box - not the result the author meant. Worse, whatever the
body does before it first awaits would have already run in the compiler process:
a target that writes a file would write it during the build, and a target that
reads the clock would bake the build machine's time into the source.

So the refusal lands at the attribute, before the wrapper is compiled or run.
Nothing in the body executes.

## Fix

Keep the method synchronous. If the work is genuinely cheap to compute, it does
not need `async` to be frozen:

```csharp
public static class Calc
{
    [CompileTime]
    public static int Double(int n) => n * 2;   // frozen
}
```

If the method must stay `async`, drop the attribute and let it run at runtime.
There is no way to freeze a value out of a state machine nobody awaits.

## See also

- [AUGUR003](AUGUR003.md) - the return type cannot be written as a literal at all
- [Limitations](../articles/limitations.md) - what Augur freezes and what it does not
