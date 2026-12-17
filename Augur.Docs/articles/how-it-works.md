# How It Works

Augur does three things during the build: find the methods, run them, and
replace their calls.

## 1. Find the methods

The generator collects every static method carrying the `[CompileTime]` attribute.
Invalid declarations are reported as diagnostics instead of crashing the
compiler, so one bad method does not stop the rest from generating.

## 2. Run them in the compiler

For each call site, Augur checks that the arguments are compile-time
constants. It then compiles the project in memory, invokes the method through
a generated wrapper, and freezes the returned value.

Only literals, `const` values, enum members and expressions built from them
count as constants. A call like `Add(x, 3)` where `x` comes from input is not
frozen, and Augur reports `AUGUR005`.

## 3. Replace the call sites

Each frozen value becomes a static field, and each call site gets its own
interceptor method in the `Augur.Interceptors` namespace:

```csharp
namespace Augur.Interceptors
{
    file static class Calculator_Add
    {
        private static readonly int _compileTime_0 = 5;

        [global::System.Runtime.CompilerServices.InterceptsLocationAttribute(1, "...")]
        public static int Add_CompileTime0(int a, int b)
        {
            return _compileTime_0;
        }
    }
}
```

The location attribute points at the exact `Add(2, 3)` in your source. When the
compiler sees that call, it routes it to `Add_CompileTime0`, which returns the frozen
value. The original `Add` remains in your source; it exists so the generator
can execute it.

## Incremental builds

Source generators run incrementally. A call site is re-evaluated only when its
method body, its arguments, or the surrounding compilation changes. A file you
did not touch keeps its frozen values.

## What to expect from the compiler

- `[CompileTime]` methods should be pure functions of their arguments.
- Compile time grows a little: each frozen call adds a small amount of work to
  the generator.
- The binary carries the frozen values as literal source, not as data loaded
  from disk.

## See also

- [Interceptors](interceptors.md)
- [Limitations](limitations.md)
