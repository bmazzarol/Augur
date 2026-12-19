# Roadmap

Augur's ceiling is set by C# 12 interceptors, not by Augur. Everything below
was measured against a real compiler, not guessed. Each row is a probe that
either produced a frozen value or produced a Roslyn error.

The plan is broken into issues. The queue lives in the
[issue tracker](https://github.com/bmazzarol/Augur/issues), sequenced by
milestone, and every issue carries its own exit criteria. Labels say what kind
of work an issue is:

| Label | Meaning |
| --- | --- |
| `release-gate` | Phase 0. Nothing ships while these are open |
| `diagnostics` | Phase 1. Augur explains itself better |
| `value-surface` | Phase 2. More types can be frozen |
| `performance` | Phase 3. Augur gets cheaper than the code it replaces |
| `code-generation` | Phase 4. Tables and generated code, not just values |
| `decision` | A design call that has not been made yet |

## Milestones

| Milestone | Contains | Definition of done |
| --- | --- | --- |
| v0.2 | Phase 0 and Phase 1 | Augur fails loudly, explains itself, and behaves exactly as it does today |
| v0.3 | Phase 2 | Arrays, enums, dates and immutable collections freeze |
| v0.4 | Phase 3 | Augur is cheaper than the code it replaces |
| v1.0 | Phase 4 | `[CompileTime]` methods with runtime arguments generate lookup tables. This is the release the roadmap exists for |

Phase 0 is the release gate. Everything after it is optional until those issues
are closed. Phase 4 depends on Phase 0 for correctness and on Phase 3 for cost;
it can be prototyped in parallel, but it does not ship before them.

## The measured ceiling

A call is interceptable when `SemanticModel.GetInterceptableLocation(invocation)`
returns a location. That single fact decides everything, and it has bounds.

## 1. Widen the value surface

**What can freeze today.** `int`, `long`, `double`, `float`, `bool`, `string`,
`char`, collections of those, nullables of those, and any expression that
serialises to one of them. Each frozen value is written into the interceptor as
a literal.

**What cannot.**

| Value | Why |
| --- | --- |
| Enum | An enum literal is `Namespace.EnumType.Value`. Roslyn rejects an attribute argument whose type is not a primitive, string, or enum literal in the interceptor's own signature position, so an enum in the target signature needs the enum type reachable from the generated file |
| `DateTime`, `TimeSpan` | No literal form; would have to be emitted as a constructor expression |
| Tuple | Element access expressions work, but the interceptor return type must name the tuple, and a private nested type in the signature is not accessible from the generated file |
| Struct | Measured: refused by `AUGUR003`. A struct with serialisable fields could be emitted as a constructor expression |
| `IReadOnlyList<T>` | Freezes today, but as a `new List<T> { ... }` literal, so the caller can mutate a value the interceptor presented as frozen |

`decimal` and `char` are not in that table because they already round-trip. Probes printed `1.2345678901234567890123456789m` and `'}'` from the frozen literal and got the same value from the real method.

The fix for most of these is an expression emitter rather than a serialiser. An
enum is `global::Namespace.Mode.On`. A `DateTime` is
`new DateTime(2026, 12, 17)`. A tuple is `(x, y)`. All three are plain
expressions, and all three are currently rejected by `AUGUR003`.

**Issues.**

1. **Overloads collide on the hint name.** Fixed. The hint name used to be
   `{TypeName}.{MethodName}.CompileTime.g.cs`, so two overloads of the same
   method produce the same name and Firebreak's `HintNameRegistry` drops the
   second:

   ```text
   error FB0002: Calculator.Add.CompileTime.g.cs would be generated more than
   once, so the second one was skipped
   ```

   The second overload is silently never frozen. Hint names now fall back to
   the qualified name plus the parameter types when the short name is taken.
2. **Nested types collide in the generated class name.** Not a problem in the
   end. `AugurTarget.TypeName` is `containingType.Name`, so two `Calculator`
   types in different outer types both render into `Calculator_Add`, but the
   generated type is `file static class`, which is scoped to its own file, so
   the two files coexist.
3. **Accessibility was discovered by accident.** Fixed. A private, protected or
   file scoped target used to produce `CS0122` inside the generated file rather
   than an Augur diagnostic. `AUGUR015` is reported at the attribute now, before
   the generator compiles anything.
4. **Collections are frozen as literals.** `AUGUR004` is now a size guard rather
   than a ban: a frozen value that serialises to more than 8192 characters is
   refused. Anything larger makes the generated file slower to compile than the
   code it replaces.
5. **Enums, `DateTime`, `TimeSpan`, tuples and structs are all rejected today**
   with `AUGUR003`, even though each is writable as an expression. `decimal`
   and `char` are not part of this list: they already serialise.

## 2. Make compile-time execution cheap

Every frozen target compiles the host compilation with an extra wrapper, emits a
PE to a memory stream, loads it and calls the wrapper.

Measured on a five-method console project with the compiler warm: 1.7 seconds
without Augur, 2.7 seconds with it. The overhead is roughly a second, and it is
mostly fixed cost. One target costs about the same as twenty; the marginal cost
of a second target is around 55 milliseconds. Heavy bodies are different: 25
targets with a 200,000-iteration loop inside each took 6.4 seconds, which is
the target's own work being done inside the compiler.

**Issues.**

1. **Side effects run inside the compiler.** Fixed by `AUGUR012`. There was no
   purity check: a `[CompileTime]` method that writes a file wrote it during the
   build. The probe confirmed it - the file existed after `dotnet build`, before
   the program was run. The generator now reads the body of every target before it
   compiles anything, validates every target before any target runs, and rejects
   the calls that reach outside the compilation.

   The scan is shallow by design. It reads the body written at the attribute, not
   the bodies of the unannotated helpers that body calls, and a target that hands
   its work to a private helper reading `DateTime.Now` still freezes the build
   machine's clock with no diagnostic. Augur is not going to chase that. C# has no
   way to prove that a method is pure, so a deeper scan would be a second best
   guess on top of the first one. The boundary is stated instead of enforced: the
   author owns everything the target calls - see
   [#38](https://github.com/bmazzarol/Augur/issues/38).
2. **Argument keys are textual.** `5` and `2 + 3` group correctly because
   `FindVariableReference` walks literal trees, but the key is the expression
   text. Two spellings of one value can produce two keys, two wrapper calls and
   two cached fields.
3. **Nothing survives a rebuild.** Every build re-emits and re-executes every
   target. Roslyn's incremental caching only helps when the target symbol and the
   invocation list are byte-identical.
4. **Numeric round-tripping is correct and untested.** `double` serialises with
   `"R"` plus `d`, `float` with `"G9"` plus `f`, `decimal` with an invariant string
   plus `m`. Probes printed `0.30000000000000004`, `1.4e-323` and
   `1.2345678901234567890123456789` from the frozen literal, bit for bit identical
   to the computed value. No test in `Augur.Tests` asserts it - see
   [#35](https://github.com/bmazzarol/Augur/issues/35).
5. **The execution machinery is a private dependency of the generator.**
   `Firebreak.dll` has to travel in the analyzer folder next to `Augur.dll`, or
   the generator dies with `CS8785`. The packaging target that copies it is
   easy to break, and the failure is a warning, not an error, so the build
   succeeds and nothing is frozen.
6. **A call site Augur cannot freeze stops the build.** `AUGUR005` is an error,
   so one runtime argument on an otherwise frozen method is enough to fail the
   compilation. A self-recursive target is the clearest case: `Value(n - 1)`
   inside the body is a call with a non-constant argument, so a method that
   calls itself cannot be frozen without a domain. `SelfRecursiveTargetIsRejected`
   pins this. The fix is a decision, not a bug: either `AUGUR005` becomes a
   warning and the call runs normally, or Augur keeps refusing mixed call sites.
   Domain targets are the escape hatch - see section 3.

## 3. Generate code, not just values

**Shipped.** A `[CompileTime]` method called with runtime arguments cannot be
folded, but it can be specialised: evaluate it over a bounded domain at build
time, emit the table, and emit an indexed lookup at the call site.

```csharp
[CompileTime(0, 255)]
static string Pad(int n) => new string('0', n);

Console.WriteLine(Pad(lineLength));   // lineLength is runtime data
```

The call site becomes a table lookup. The function is evaluated 256 times in the
compiler and never at runtime. That is the closest C# can get to Zig's
`comptime`: not "run anything during compilation", but "run the part that is
known, and generate code for the part that is not".

The generated interceptor is a table, a bounds check and a fallback:

```csharp
namespace Augur.Interceptors
{
    file static class Text_Pad
    {
        private static readonly string[] _domain_0 = new string[] { "", "0", "00" };

        [InterceptsLocation(1, "...")]
        public static string Pad_CompileTime0(int n)
        {
            if (n < 0 || n > 2)
            {
                return global::Text.Pad(n);
            }

            return _domain_0[n];
        }
    }
}
```

**What was measured before shipping.**

1. **Interception is per call site, not per argument.** The interceptor handles
   every call at that location, whatever the argument turns out to be, so a
   domain is only useful with a fallback for out-of-domain values. The fallback
   has to reach the original method without being intercepted again, and it does:
   Roslyn does not feed a generator's own output back into that generator, so a
   call inside an interceptor body is not itself a call site. `Pad(1000)` printed
   the real `Pad` output while `Pad(2)` came from the table.
2. **Recursion inside the target body works, with a caveat.** A self-recursive
   `Fib` with a domain of `0..10` answered `Fib(10)` from the table with no
   runtime calls. `Fib(12)` fell back and walked the recursion at runtime,
   re-entering the interceptor at every step. Correct, but the bounds check runs
   on every step, so the domain has to be chosen with the recursion in mind.
3. **A range is not a legal attribute argument.** `[CompileTime(domain: 0..1024)]`
   is not valid C#, so the API is two integer arguments, `min` then `max`, written
   positionally or named. `AUGUR011` rejects an empty, inverted or oversized
   domain, and a bound the compiler cannot resolve to a constant.
4. **Only integral domains are indexable.** The table is indexed by the argument,
   so the method must take exactly one integral parameter. A `string` argument
   cannot be a table index, and multi-parameter domains are a cartesian product:
   two parameters each spanning 1024 values is a million evaluations in the
   compiler. Both are refused rather than silently exploded.
5. **The signature has to be reproduced exactly.** `ref`, `out`, `in`, default
   values and `params` all have to appear in the interceptor signature or the
   compiler rejects the interception. Domains currently require a plain single
   parameter, so those cases are reported by `AUGUR011` instead of emitting
   broken code.

**Still open.**

1. **Enum domains.** `char` domains already ship, indexed by code point. An enum
   parameter is not indexable yet: `[CompileTime(0, 2)]` on a `Mode` parameter is
   refused by `AUGUR011` even when the bounds are cast to `int`. Strings are
   explicitly refused because a dictionary lookup is not cheaper than the original
   call.
2. **Per-parameter domains.** A method with two parameters could freeze the pair
   as a nested table when the product fits the budget. The budget has to be
   stated before the product is computed.
3. **Visibility.** There is no way for a user to see the table that was baked in.
   `EmitCompilerGeneratedFiles` shows it, but a diagnostic or a dump flag would
   make the feature legible.

## Non-goals

These are not deferred; they are outside what the platform allows.

- **Instance methods.** An interceptor must declare a matching `this` parameter.
  A generated class cannot be the user's class, so there is no way to satisfy
  `CS9148`. Extension methods are not on this list: measured, a
  `[CompileTime]` extension method intercepts and freezes normally.
- **Constructors, property access and operators.** They are not invocations, so
  Roslyn never produces an interceptable location for them.
- **Local functions.** Interceptors must be ordinary member methods of a type.
  Today Augur says nothing at all when the attribute lands on one, which is the
  bug; the refusal is the feature - see
  [#37](https://github.com/bmazzarol/Augur/issues/37).
- **Arbitrary code at build time.** Augur will not become a scripting engine.
  `[CompileTime]` methods are compiled and executed, but they are still C#, and
  they must be pure for the result to mean anything.

## Diagnostics to add

Diagnostics are added when they ship, so this list is a plan, not a claim.

| ID | Message | Why |
| --- | --- | --- |
| `AUGUR011` | The declared domain is empty, inverted, too wide or not indexable | Shipped. Guards the code generation in section 3 |
| `AUGUR012` | Target reads outside the compilation | Shipped. `DateTime.Now`, `Random`, file or network access are named at the attribute before the method is run |
| `AUGUR013` | Target is an instance or extension method | Split out of `AUGUR001`; the reason is `CS9148`, and it is unfixable |
| `AUGUR014` | Parameter kinds cannot be reproduced in the interceptor | `out`, `ref`, `in`, `params` mismatches |
| `AUGUR015` | A type in the target signature is not accessible from the interceptor | Shipped. The `CS0122` that used to surface inside the generated file is now reported at the attribute |
| `AUGUR016` | Generic call site has type arguments from an enclosing type parameter | `CS9144` |
| `AUGUR017` | Two interceptors target the same call site | Generator bug or user-written attribute |
| `AUGUR018` | `async` target | The wrapper is compiled and its synchronous prefix runs in the compiler; nothing awaits the task, so the value is an `AsyncStateMachineBox` and the refusal currently comes from `AUGUR003` |
| `AUGUR019` | Debug dump of the frozen value and its call sites | A debug flag, for people who need to see what got baked in |
| `AUGUR020` | A multi-parameter domain is larger than the budget | The cartesian product of the parameter domains |
| `AUGUR021` | Target is a local function | The attribute is on a declaration Roslyn cannot intercept. Silent today - [#37](https://github.com/bmazzarol/Augur/issues/37) |
| `AUGUR022` | The target has no interceptable call site | Nothing was frozen, and the author is not told. Silent for targets inside generic types - [#39](https://github.com/bmazzarol/Augur/issues/39) |

`AUGUR004` is already taken. It used to reject arrays; it now refuses a frozen
value that is too large to write into the generated file.

A namespace diagnostic is not on the list. Roslyn reports `CS9137` when an
interceptor lives in a namespace that the project has not opted in, and the
message already contains the exact line to add to the project. Augur has nothing
to add to that.

## Before writing anything

Build the probe first. A probe is a console project with the analyzer attached,
one `[CompileTime]` method, and a call site, run with

```bash
dotnet build -p:EmitCompilerGeneratedFiles=true -p:GeneratedFilesOutputPath=gen
```

and then read `gen`. That is how every claim in this document was produced.

Build each case with `-p:UseSharedCompilation=false`. The shared compiler
process caches incremental generator output, so a probe run that reuses
`VBCSCompiler` can report zero attributes for a file that does have them.
