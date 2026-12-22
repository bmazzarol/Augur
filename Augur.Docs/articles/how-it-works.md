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

A method with a domain is handled differently. Instead of reading the
arguments at the call sites, Augur evaluates the method once for every value
between `min` and `max`, in a single loop inside the wrapper, and keeps the
results as one table. The call sites are then intercepted with a lookup, so an
argument the compiler has never seen is still frozen.

Two decisions follow from the frozen value:

- An immutable result (a number, a string, a char) becomes a
  `private static readonly` array, and the interceptor indexes it after a bounds
  check.
- A mutable result (an array, a list, a dictionary) cannot be shared, because a
  static table would hand the same instance to every call site. Those domains
  are emitted as a `switch` with one arm per value, so each call builds its own.

Both forms end with the same fallback: an argument outside the domain calls the
original method. That is legal because a generator does not scan its own output,
so the call inside an interceptor body is not itself a call site.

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

## What the domain costs

A domain is evaluated `max - min + 1` times in the compiler, not once per call
site. That is why the range is capped at 4096 values, and why the emitted table
has to fit in 65536 characters. In a measured probe, adding a 4096-wide domain
to a project that already used Augur did not change the build time at all: the
generator's fixed cost dominates.

## Incremental builds

Source generators run incrementally. A call site is re-evaluated only when its
method body, its arguments, or the surrounding compilation changes. A file you
did not touch keeps its frozen values.

## What to expect from the compiler

- `[CompileTime]` methods have to be pure functions of their arguments. Augur does
  not check this: the method runs in the compiler and the result is frozen, so a
  body that reads the clock or the file system bakes that fact into the source.
  Purity is the author's responsibility.
- Compile time grows a little: each frozen call adds a small amount of work to
  the generator.
- The binary carries the frozen values as literal source, not as data loaded
  from disk.

## See also

- [Interceptors](interceptors.md)
- [Limitations](limitations.md)
