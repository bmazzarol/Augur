# Limitations

Augur is Tier 1. These are the edges, and what to do about them.

## What it does not do

- **Instance methods.** `AUGUR001`. Augur has no object to invoke the method
  on.
- **Generic methods.** `AUGUR002`. Each frozen value is one concrete value;
  type arguments would need a value per instantiation.
- **Runtime arguments.** `AUGUR005`. Only literals, `const` values and enum
  members are evaluable.
- **Custom return types.** `AUGUR003`. Structs, classes, tuples and enums are
  not written back as literals.
- **Arrays.** `AUGUR004`. A frozen array is a mutable shared static, so one
  caller could corrupt every other caller's view. Return a `List<T>`.
- **Async methods.** A `[CompileTime]` method runs synchronously in the compiler
  process.
- **Side effects.** Augur assumes the method is pure. Reads from the file
  system or the network are not reproducible and may throw `AUGUR007`.

## Compile-time cost

Each frozen call compiles the project in memory and executes a wrapper. For a
handful of methods this is invisible. For thousands of call sites, the
generator work is measurable.

## Silent fallback without the namespace

If `Augur.Interceptors` is not in `InterceptorsNamespaces`, calls run at
runtime with no warning. The frozen values are still generated; they are just
never used.

## Where to go next

For template rendering at compile time, see
[Cutout](https://bmazzarol.github.io/Cutout/), which generates string
building code from Liquid style templates. For located generator failures and
`Result` pipelines, see
[Firebreak](https://bmazzarol.github.io/Firebreak/), which Augur uses to
report its diagnostics. For compile-time execution that handles generic
methods, see [Comptime](https://github.com/sebastienros/comptime), the prior
art Augur is built on.
