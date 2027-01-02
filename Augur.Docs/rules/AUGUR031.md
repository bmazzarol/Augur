# AUGUR031 - Compile-time rewrite evaluation failed to compile

**Severity:** error - the stub's call sites are not rewritten, and the build fails.

Augur emits the compilation in memory to evaluate the rewrite domain inside the
compiler. The domain is the stub's first parameter's frozen value: a
`[CompileTime]` method call or a `static readonly` field. If the project does
not compile, the wrapper that evaluates the domain does not emit either, and
the rewrite cannot unfold.

```text
error AUGUR031: Augur could not compile the host project to evaluate the
rewrite domain of stub 'Unroll': ...
```

## Fix

Fix the compilation errors the host reports. The rewrite runs inside the
compiler, so a project that does not compile has no frozen values to unfold -
the same rule that makes `AUGUR006` fire for a frozen target.

## See also

- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the
  capability and its rules
- [AUGUR006](AUGUR006.md) - the same failure for a `[CompileTime]` target
