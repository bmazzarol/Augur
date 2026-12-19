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
| AUGUR005 | An argument is not a constant | error | [AUGUR005](AUGUR005.md) |
| AUGUR006 | The host project would not compile | error | [AUGUR006](AUGUR006.md) |
| AUGUR007 | Compile-time execution threw | error | [AUGUR007](AUGUR007.md) |
| AUGUR008 | The result could not be serialized | error | [AUGUR008](AUGUR008.md) |
| AUGUR009 | Interceptors need C# 12 | error | [AUGUR009](AUGUR009.md) |
| AUGUR010 | The call cannot be intercepted | warning | [AUGUR010](AUGUR010.md) |
| AUGUR011 | The frozen domain is not usable | error | [AUGUR011](AUGUR011.md) |
| AUGUR012 | The target reads outside the compilation | error | [AUGUR012](AUGUR012.md) |
| AUGUR015 | The target is not accessible from the generated code | error | [AUGUR015](AUGUR015.md) |
| AUGUR021 | The target is a local function | error | [AUGUR021](AUGUR021.md) |
| AUGUR022 | The target has no call site to intercept | warning | [AUGUR022](AUGUR022.md) |

## The rules worth memorising

A `[CompileTime]` method has to be **static** and **non-generic**, and it has to
return something that can be written back as a literal: primitives, `string`,
`char`, `null`, and collections of those.

It also has to read nothing outside the compilation. `AUGUR012` refuses a body
that touches the clock, the file system, the environment, the network, a random
number or the console.

Everything else is a diagnostic with a specific fix.

## See also

- [Limitations](../articles/limitations.md) - what Augur does not do
- [Interceptors](../articles/interceptors.md) - why the interceptor opt in matters
