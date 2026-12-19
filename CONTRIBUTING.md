# How to Contribute

First check to see if the issue/feature already exists.

If not create an issue, outline the scope of the requirement.

Once the issue is aired and groomed, create a fork and work through the
implementation.

Building the solution will install commit hooks to enforce the basic standards.

Have fun :smile:

## The queue

The roadmap is the argument. The issues are the queue, sequenced by milestone:

| Milestone | Contains | Definition of done |
| --- | --- | --- |
| v0.2 | Phase 0 and Phase 1 | Augur fails loudly, explains itself, and behaves exactly as it does today |
| v0.3 | Phase 2 | Arrays, enums, dates and immutable collections freeze |
| v0.4 | Phase 3 | Augur is cheaper than the code it replaces |
| v1.0 | Phase 4 | `[CompileTime]` methods with runtime arguments generate lookup tables |

Labels say what kind of work an issue is: `release-gate`, `diagnostics`,
`value-surface`, `performance`, `code-generation`, `decision`.

## Three rules

- **Measure before changing.** A probe that runs on a real compiler, not a guess
  about what Roslyn allows.
- **A test pins the behaviour.** For generators that means a Verify snapshot of
  the generated code, plus a consumer program that actually runs and prints the
  frozen value. The driver alone cannot prove interception, because
  `InterceptorsNamespaces` is a compiler option the driver does not carry.
- **Silent is a bug.** If Augur cannot do something, it says so with a
  diagnostic. It never quietly does nothing.

An issue is closed when its exit criteria are all checked.
