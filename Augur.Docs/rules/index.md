# Diagnostics

**Every Augur code, what it means and how to fix it.**

The generator never crashes the compilation. Every problem is reported against the
method or the call site that caused it.

| ID | Rule | Severity | Page |
| --- | --- | --- | --- |
| AUGUR001 | The method is not static | error | [AUGUR001](AUGUR001.md) |
| AUGUR002 | The method is generic | error | [AUGUR002](AUGUR002.md) |
| AUGUR003 | The return type cannot be serialized | error | [AUGUR003](AUGUR003.md) |
| AUGUR004 | The frozen value is too large to emit | error | [AUGUR004](AUGUR004.md) |
| AUGUR005 | An argument is not a constant | warning | [AUGUR005](AUGUR005.md) |
| AUGUR006 | The host project would not compile | error | [AUGUR006](AUGUR006.md) |
| AUGUR007 | Compile-time execution threw | error | [AUGUR007](AUGUR007.md) |
| AUGUR008 | The result could not be serialized | error | [AUGUR008](AUGUR008.md) |
| AUGUR009 | Interceptors need C# 12 | error | [AUGUR009](AUGUR009.md) |
| AUGUR010 | The call cannot be intercepted | warning | [AUGUR010](AUGUR010.md) |
| AUGUR011 | The frozen domain is not usable | error | [AUGUR011](AUGUR011.md) |
| AUGUR015 | The target is not accessible from the generated code | error | [AUGUR015](AUGUR015.md) |
| AUGUR018 | An async method cannot be frozen | error | [AUGUR018](AUGUR018.md) |
| AUGUR021 | The target is a local function | error | [AUGUR021](AUGUR021.md) |
| AUGUR022 | The target has no call site to intercept | warning | [AUGUR022](AUGUR022.md) |
| AUGUR023 | Read-only collections need System.Collections.Immutable | error | [AUGUR023](AUGUR023.md) |

## The rules worth memorising

A `[CompileTime]` method has to be **static** and **non-generic**, and it has to
return something that can be written back as a literal: primitives, `string`,
`char`, `null`, enums, and collections of those.

What the body reads is the author's responsibility: the method runs in the
compiler and whatever it returns is frozen into the source, so a body that reads
the clock or writes a file bakes that fact in. Augur does not check purity - see
[Limitations](../articles/limitations.md).

Everything else is a diagnostic with a specific fix.

## See also

- [Limitations](../articles/limitations.md) - what Augur does not do
- [Interceptors](../articles/interceptors.md) - why the interceptor opt in matters
