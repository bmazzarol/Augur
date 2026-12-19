# Limitations

Augur is Tier 1. These are the edges, and what to do about them.

## What it does not do

- **Instance methods.** `AUGUR001`. Augur has no object to invoke the method
  on.
- **Private and file scoped methods.** `AUGUR015`. Augur calls the method from
  namespaces it generates, so the target and every type containing it have to be
  public or internal. A `file` scoped type is visible only in its own file, and
  the interceptor is another file.
- **Local functions.** `AUGUR021`. A function declared inside a statement is not a
  method declaration, so Roslyn cannot intercept it. Augur now reports the
  attribute instead of saying nothing.
- **Generic methods.** `AUGUR002`. Each frozen value is one concrete value;
  type arguments would need a value per instantiation.
- **Runtime arguments.** `AUGUR005`. Only literals, `const` values and enum
  members are evaluable, unless the method declares a domain - see
  [lookup tables](getting-started.md#lookup-tables-for-runtime-arguments).
- **Wide domains.** `AUGUR011`. A domain is a table, and a table costs build
  time. Augur caps it at 4096 values, and the bounds have to be constants the
  parameter type can actually represent.
- **Custom return types.** `AUGUR003`. Structs, classes, tuples, enums, `DateTime`
  and `TimeSpan` are not written back as literals. `decimal` and `char` are, and
  round-trip exactly. Neither are multidimensional arrays: a rank 2 or higher
  array has no literal form, so it is refused before the generator tries to
  serialize it.
- **Comparers on frozen dictionaries.** A frozen `Dictionary<K, V>` is written as
  a literal, so it is rebuilt with the default comparer. A dictionary the method
  created with a custom key comparer keeps its entries but not its comparer, so
  key lookups after the freeze use `EqualityComparer<K>.Default`. Freeze the
  entries, not the comparison rule.
- **Very large frozen values.** `AUGUR004`. A frozen value is refused when it
  serialises to more than 8192 characters, or when a domain table serialises to
  more than 65536. Arrays, lists and dictionaries are frozen as
  literals written into the interceptor body, so each call gets its own instance
  and no caller can corrupt another's view.
- **Async methods.** The wrapper Augur builds for an `async` target is compiled
  and executed in the compiler, and the synchronous prefix of the body runs there.
  Nothing awaits the task, so the value Augur would freeze is the state machine
  box, not the result, and the refusal surfaces as `AUGUR003` naming an
  `AsyncStateMachineBox`. A plain "async is not supported" diagnostic is tracked
  as `AUGUR018`.
- **Side effects.** `AUGUR012`. Augur refuses a `[CompileTime]` method that reads
  the clock, randomness, the file system, the environment, the network or the
  console, because the value baked into the source would be a fact about the
  machine that built it. The check reads the body written at the attribute. It does
  not follow calls into unannotated helpers, and it cannot: C# has no way to prove
  that a method is pure, so a deeper scan would only replace one guess with a more
  expensive one. A target that hands its work to a private helper reading
  `DateTime.Now` freezes the build machine's clock, and nothing is reported.
- **Compile time assets.** `AUGUR012` refuses a body that reads a file, and
  `AUGUR004` caps a frozen value at 8192 serialised characters. Measured: 700
  bytes of inline data fit, 800 do not. A binary asset therefore has no
  compile time story, and there is no asset pipeline. Load assets at run time.
- **Targets inside a generic type.** `Box<int>.Twice(21)` is not an interceptable
  call, so a `[CompileTime]` method declared inside a generic type is collected,
  validated, and then produces nothing. `AUGUR022` reports it at the attribute
  instead of staying silent.

## Purity is the author's responsibility

Augur cannot prove that a target is pure, so it checks what it can see and leaves
the rest to you. Two rules keep a freeze honest:

1. Nothing in the call graph reads the clock, the file system, the environment, the
   network, the console or a random number.
2. A helper that does read one of those is annotated with `[CompileTime]` as well.
   Annotated targets are all validated before any of them run, so a helper that
   fails `AUGUR012` stops the whole freeze rather than sneaking a value through the
   target that calls it.

An unannotated helper is not checked, and it is not the generator's job to guess
what it does. `AUGUR012` rejects the calls it can name in the body it was given.
Everything below that line is yours.

## Compile-time cost

Each frozen call compiles the project in memory and executes a wrapper. For a
handful of methods this is invisible. For thousands of call sites, the
generator work is measurable.

A domain is evaluated once per value in the range, not once per call site, so a
4096-wide domain is 4096 evaluations inside the compiler. Keep domains as narrow
as the problem allows.

A domain whose result is mutable - an array, a list, a dictionary - cannot share
one instance between call sites, so Augur emits a `switch` over the domain
instead of a table. Same correctness, slightly bigger generated file.

## The interceptor namespace has to be opted in

Interception is a compiler feature, not a library one. If `Augur.Interceptors`
is not in `InterceptorsNamespaces`, the compiler rejects the generated code:

```text
error CS9137: The 'interceptors' feature is not enabled in this namespace. Add
'<InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>'
to your project.
```

That is Roslyn talking, not Augur, and it happens at the generated file rather
than at the attribute. The fix is the line above.

## Where to go next

For template rendering at compile time, see
[Cutout](https://bmazzarol.github.io/Cutout/), which generates string
building code from Liquid style templates. For located generator failures and
`Result` pipelines, see
[Firebreak](https://bmazzarol.github.io/Firebreak/), which Augur uses to
report its diagnostics. For compile-time execution that handles generic
methods, see [Comptime](https://github.com/sebastienros/comptime), the prior
art Augur is built on.
