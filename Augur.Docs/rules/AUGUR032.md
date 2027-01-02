# AUGUR032 - The rewrite stub has no call site

**Severity:** warning - the stub and its trigger carry no effect.

A rewrite unfolds the call sites of its stub. With no call site, the stub and
its trigger carry no effect, and the attribute is doing nothing without saying
so - cheaper to report than to leave the author hunting for an unrolled body
that was never written.

```text
warning AUGUR032: [CompileTimeRewrite] stub 'Unroll' is never called, so
nothing is rewritten from it. Drop the stub and its trigger, or call it.
```

## Fix

Call the stub, or drop the stub and its trigger.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the
  capability and its rules
- [AUGUR022](AUGUR022.md) - the same silence for a `[CompileTime]` target
