# AUGUR011 - The frozen domain is not usable

**Severity:** error - the method is not frozen, and the build fails.

A domain turns a `[CompileTime]` method into a lookup table. The interceptor
indexes that table with the argument, so the method has to be indexable and the
table has to fit in the build.

```text
error AUGUR011: [CompileTime] method 'Pad' declares a domain 0..5000. A domain
needs one integral parameter, no ref or default, min not greater than max, and
no more than 4096 values
```

## When it happens

A domain is declared with two integer arguments, the smallest and the largest
argument the method can be called with:

```csharp
[CompileTime(0, 255)]
static string Pad(int n) => new string('0', n);
```

`AUGUR011` is reported when:

- the domain is empty or inverted, so `min` is greater than `max`
- the domain spans more than 4096 values
- the method has more than one parameter, or its single parameter is not
  integral, so the table cannot be indexed
- the single parameter has a default value, or is `ref`, `out` or `in`

## Fix

Narrow the domain, or drop it.

```csharp
// Too wide.
[CompileTime(0, 5000)]
static string Pad(int n) => new string('0', n);

// Within the budget. Calls outside 0..64 fall back to the real method.
[CompileTime(0, 64)]
static string Pad(int n) => new string('0', n);
```

Values outside the domain are not frozen. The generated interceptor checks the
bounds and calls the original method for anything outside the range, so a
narrow domain is safe: it only answers the calls that are cheap to answer.

## See also

- [Getting started](../articles/getting-started.md) - the lookup table example
- [AUGUR004](AUGUR004.md) - the size limit on a frozen value
