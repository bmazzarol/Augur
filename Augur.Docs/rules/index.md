# Diagnostics

**Every Augur code, what it means and how to fix it.**

The generator never crashes the compilation. Every problem is reported against the
method or the call site that caused it.

| ID | Rule | Severity | Page |
| --- | --- | --- | --- |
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
| AUGUR023 | Frozen dictionaries need System.Collections.Immutable | error | [AUGUR023](AUGUR023.md) |
| AUGUR024 | The receiver is in the global namespace | error | [AUGUR024](AUGUR024.md) |
| AUGUR025 | The containing type must be partial | error | [AUGUR025](AUGUR025.md) |
| AUGUR026 | The instance target has no accessible parameterless constructor | error | [AUGUR026](AUGUR026.md) |
| AUGUR027 | The rewrite link is broken | error | [AUGUR027](AUGUR027.md) |
| AUGUR028 | The rewrite domain is not iterable | error | [AUGUR028](AUGUR028.md) |
| AUGUR029 | The rewrite has no template | error | [AUGUR029](AUGUR029.md) |
| AUGUR030 | The containing method cannot carry the rewrite | error | [AUGUR030](AUGUR030.md) |
| AUGUR031 | Compile-time rewrite evaluation failed to compile | error | [AUGUR031](AUGUR031.md) |
| AUGUR032 | The rewrite stub has no call site | warning | [AUGUR032](AUGUR032.md) |
| AUGUR033 | A reference to the rewritten method cannot be intercepted | warning | [AUGUR033](AUGUR033.md) |

## The rules worth memorising

A `[CompileTime]` method lives on a **partial** type in a **namespace you have
opted in**, static or instance, and it has to return something that can be
written back as a literal: primitives, `string`, `char`, `null`, enums, and
collections of those.

What the body reads is the author's responsibility: the method runs in the
compiler and whatever it returns is frozen into the source, so a body that reads
the clock or writes a file bakes that fact in. Augur does not check purity - see
[Limitations](../articles/limitations.md).

A rewrite stub lives on a **partial** type too - the rewritten body is emitted
as a part of the receiver - and its link is the attribute: the stub is static,
the attribute sits on its first parameter, and the named trigger is a private
static method with an empty body. `AUGUR027` to `AUGUR032` are the rewrite
rules, one per refusal.

Everything else is a diagnostic with a specific fix.

## See also

- [Limitations](../articles/limitations.md) - what Augur does not do
- [Interceptors](../articles/interceptors.md) - why the interceptor opt in matters
- [Compile-time rewriting](../articles/compile-time-rewriting.md) - the rewrite
  capability and its worked examples
