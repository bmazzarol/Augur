# Worklist

The roadmap is the argument. This is the queue. Every item below is an issue
waiting to be opened, sequenced so that each one unblocks the next. The three
tier plans in the roadmap map to the phases here: the value surface is Phase 2,
the cost work is Phase 3, and code generation is Phase 4.

Three rules apply to all of them:

- **Measure before changing.** A probe that runs on a real compiler, not a
  guess about what Roslyn allows.
- **A test pins the behaviour.** For generators that means a Verify snapshot of
  the generated code, plus a consumer program that actually runs and prints the
  frozen value. The driver alone cannot prove interception, because
  `InterceptorsNamespaces` is a compiler option the driver does not carry.
- **Silent is a bug.** If Augur cannot do something, it says so with a
  diagnostic. It never quietly does nothing.

## Phase 0 — stop the quiet failures

Nothing else matters while Augur can fail without telling anyone.

| # | Issue | Status | Exit criteria |
| --- | --- | --- | --- |
| 0.1 | Overloads of a `[CompileTime]` method share a hint name | Done. Two `Add` overloads produced `error FB0002: Calculator.Add.CompileTime.g.cs would be generated more than once, so the second one was skipped`. Hint names now carry the parameter types when the short name is taken | Both overloads freeze. `OverloadsGenerateSeparateFiles` and `OverloadsAreBothIntercepted` cover it |
| 0.2 | Nested types with the same simple name collide in the generated class name | Not a problem. The generated type is `file static class`, so two files may each declare `Calc_Add` with no conflict. A probe with two same named file scoped classes in one namespace compiled | `SameNamedNestedTypesDoNotCollide` keeps it pinned |
| 0.3 | A type in the target signature can be inaccessible to the interceptor | Done. The generator walks the target and everything containing it before it compiles anything, and reports `AUGUR015` at the attribute. A target that is private, protected, private protected or inside a `file` scoped type is named in the message | `PrivateTargetIsRejectedWithAUGUR015`, `TargetInAPrivateNestedTypeIsRejectedWithAUGUR015`, `TargetInAFileScopedTypeIsRejectedWithAUGUR015`, `ProtectedTargetIsRejectedWithAUGUR015`, `TheAccessibilityDiagnosticPointsAtTheAttribute` and `APrivateTargetFailsARealBuildWithAUGUR015` |
| 0.4 | The generator's private dependency can be missing and the build still succeeds | Open. `CS8785: Generator 'AugurSourceGenerator' failed to generate source`, warning not error; the program runs and nothing is frozen | The pack target fails loudly when `Firebreak.dll` is not beside `Augur.dll`. A test installs the package into a scratch project and asserts interception happened |
| 0.5 | Side effects run inside the compiler | Done. The generator reads the body of every `[CompileTime]` method before it compiles anything, and reports `AUGUR012` at the attribute when the body reaches the clock, the file system, the environment, the network, randomness or the console | `ATargetThatReadsTheClockIsRejectedWithAUGUR012`, `ATargetThatUsesRandomIsRejectedWithAUGUR012`, `ATargetThatWritesAFileIsRejectedWithAUGUR012`, `ATargetThatPrintsToTheConsoleIsRejectedWithAUGUR012`, `ATargetThatCreatesAGuidIsRejectedWithAUGUR012`, `TheSideEffectDiagnosticNamesTheOffendingCall`, `TheSideEffectDiagnosticPointsAtTheAttribute`, `TheRejectedCallsAreDocumented`, `ADateWrittenAsALiteralIsNotASideEffect` and `ASideEffectTargetFailsARealBuildWithAUGUR012` |

Phase 0 is the release gate. Everything after it is optional until these are
closed.

## Phase 1 — the diagnostics people need

These are cheap, they do not change semantics, and they remove support
questions.

| # | Issue | Exit criteria |
| --- | --- | --- |
| 1.1 | Split instance and extension targets into `AUGUR013` | The current message says "not supported". The real reason is `CS9148`, and it is not fixable. The diagnostic says why, and points at the non-goals page |
| 1.2 | Report parameter kinds that cannot be reproduced (`AUGUR014`) | `out`, `ref`, `in` and `params` all have signature traps. Each trap has a test that produces the diagnostic instead of a Roslyn error |
| 1.3 | Generic call sites with type arguments from an enclosing type parameter (`AUGUR016`) | Roslyn fails with `CS9144`; Augur reports nothing useful. The diagnostic names the call site and the enclosing generic |
| 1.4 | `async` targets (`AUGUR018`) | Interception works for `Task<T>`, execution in the compiler does not. The diagnostic explains that `async` bodies are not executed at build time |
| 1.5 | Debug dump (`AUGUR019`) | Nobody can see what got baked in. `-p:AugurDebug=true` emits a file listing each target, its argument groups and the frozen values |
| 1.6 | Decide what a call site Augur cannot freeze should do | `AUGUR005` is an error today, so one runtime argument on an otherwise frozen method fails the build, and a method that calls itself cannot be frozen at all. Either it becomes a warning and the call runs normally, or mixed call sites stay illegal and the docs say so loudly. `SelfRecursiveTargetIsRejected` pins the current behaviour; whichever way it goes, a test covers both a frozen and a runtime call site of the same method |

## Phase 2 — widen the value surface

Ordered by how much users hit them.

| # | Issue | Status | Exit criteria |
| --- | --- | --- | --- |
| 2.1 | Arrays as per-call-site literals | Done. A frozen array or list is written into the interceptor body as a literal, so each call builds its own instance. `ArrayResultIsFrozen` and `FrozenValuesAreNotSharedBetweenCallSites` pin it | `Squares(3)` emits `new int[] { 1, 4, 9 }` in the interceptor, not a shared static |
| 2.2 | Size guard | Done, as `AUGUR004`: a frozen value that serialises to more than 8192 characters is refused. `OversizedFrozenValueIsRejected` pins it | The budget and the measured size are both in the message |
| 2.3 | Enums | Open | `WhichMode(3)` freezes to `Mode.On`. Private enum types are reported by `AUGUR015`, not emitted broken |
| 2.4 | `decimal`, `char`, `DateTime`, `TimeSpan` | Open | Each round-trips: the emitted literal reproduces the value at runtime. A test asserts the printed value equals the frozen one |
| 2.5 | Tuples and simple structs | Open | A struct whose fields are all serialisable is emitted as a constructor expression; otherwise `AUGUR003` with the offending field named |
| 2.6 | `IReadOnlyList<T>` and `IReadOnlyDictionary<K, V>` | Open | Frozen as immutable literals; mutating the returned collection is impossible |

## Phase 3 — make it cheap

Only worth doing once the surface is stable, because the cost is mostly fixed.

| # | Issue | Exit criteria |
| --- | --- | --- |
| 3.1 | Canonical argument keys | `Add(5, 2)` and `Add(2 + 3, 2)` are one group, one wrapper call, one field. Test counts the emitted fields |
| 3.2 | Cross-build cache | Rebuilding an unchanged project does no emit and no execution. Measured: second build of the five-target probe drops to the plain-build baseline |
| 3.3 | Expression evaluator for single-expression bodies | Bodies that are literals, arithmetic and comparisons are evaluated without emitting a PE. The five-target probe drops from 2.7 s to under 2.0 s |
| 3.4 | Benchmark harness | A benchmark project under `Augur.Benchmarks` that reports build time with and without Augur, checked in CI |

## Phase 4 — generate code, not values

The interesting part. Nothing here starts until Phase 0 is closed, because the
design depends on facts about generated code that are currently unpinned.

| # | Issue | Status | Exit criteria |
| --- | --- | --- | --- |
| 4.1 | Pin the "generated code is not re-scanned" fact | Done. `ArgumentOutsideTheDomainFallsBackToTheRealMethod` puts a call to the target inside an interceptor body and asserts the real method runs | `Pad(1000)` printed the real `Pad` result while `Pad(2)` came from the table |
| 4.2 | Decide the domain API | Done. `[CompileTime(min, max)]` takes two integer bounds, positionally or named. A range like `0..1024` is not a legal attribute argument, and the docs say so | `DomainTableAnswersRuntimeArguments` and `InvertedDomainIsRejected` pin both ends of the syntax |
| 4.3 | Evaluate the domain in one emit | Done. The wrapper loops over the domain once and returns one array | Measured with `UseSharedCompilation=false`: a plain build of the probe took 1.55 s, the same build with Augur and one frozen value 2.10 s, and the same build with a 4096-wide domain 2.10 s. The table costs nothing beyond the fixed Augur overhead |
| 4.4 | Emit the table, the bounds check and the fallback | Done. The table is a `private static readonly` array in the generated file; out-of-domain arguments call the original method | `ADomainEmitsOneTableAndOneBoundsCheck` asserts the emitted table, the guard and the fallback |
| 4.5 | Domain budget and `AUGUR011` | Done. Empty, inverted and oversized domains are `AUGUR011`; a domain with more than one parameter is `AUGUR011` too | `OversizedDomainIsRejected`, `InvertedDomainIsRejected` and `DomainWithTwoParametersIsRejected` |
| 4.6 | Recursion semantics | Done. A self-recursive target with a domain freezes the domain; calls outside it walk the recursion at runtime | `SelfRecursiveTargetWithADomainIsFrozen` checks `Fib(6)`, `Fib(10)` and `Fib(12)` |
| 4.7 | Multi-parameter domains | Open. Cartesian products are refused today | A product within the budget freezes as a nested table; otherwise `AUGUR020` says what the product would have been |
| 4.8 | Enum and `char` domains | Open | Indexable domains extend to enums and chars. Strings are explicitly refused, with the reason in the diagnostic |
| 4.9 | Documentation and examples | Done. Getting started, limitations and `AUGUR011` describe the table, the fallback and the budget | A worked example generates a table, explains the fallback and states the budget |

## Sequencing

```text
Phase 0 ──┬──> Phase 1 ──┬──> Phase 2 ──> Phase 3
          └──> Phase 4 ─────────────────────────────
```

Phase 4 depends on Phase 0 for correctness and on Phase 3 for cost. It can be
prototyped in parallel, but it does not ship before them.

## Definition of done

- **v0.2** — Phase 0 and Phase 1. Augur fails loudly, explains itself, and
  behaves exactly as it does today.
- **v0.3** — Phase 2. Arrays, enums, dates and immutable collections freeze.
- **v0.4** — Phase 3. Augur is cheaper than the code it replaces.
- **v1.0** — Phase 4. `[CompileTime]` methods with runtime arguments generate
  lookup tables. This is the release the roadmap exists for.
