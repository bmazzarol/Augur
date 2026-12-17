# Diagnostics

Augur reports every problem against the code that caused it instead of
crashing with `AD0001`.

| ID | Severity | Meaning |
| --- | --- | --- |
| AUGUR001 | Error | The method is not static. |
| AUGUR002 | Error | Generic methods are not supported. |
| AUGUR003 | Error | The return type cannot be serialized to source. |
| AUGUR004 | Error | Array return types are rejected because they are mutable. |
| AUGUR005 | Error | A call argument is not a constant expression. |
| AUGUR006 | Error | The project could not be compiled to run the method. |
| AUGUR007 | Error | The method threw while running at compile time. |
| AUGUR008 | Error | The result could not be turned into a literal. |
| AUGUR009 | Error | Interceptors need C# 12 or later. |
| AUGUR010 | Warning | A call site could not be intercepted, so it runs at runtime. |

## Fixing the common ones

**AUGUR001**: `[CompileTime]` needs a `static` method. Augur cannot construct an
instance in the compiler.

**AUGUR005**: replace the argument with a literal, a `const`, or an enum
member. `Add(GetFromDatabase(), 3)` is not evaluable at compile time.

**AUGUR007**: the method ran and threw. Augur treats `[CompileTime]` methods as pure
functions; side effects such as file access or network calls are not
guaranteed to work and surface as this diagnostic.

**AUGUR009**: set `<LangVersion>12</LangVersion>` (or newer) in your project.

## See also

- [Limitations](limitations.md)
