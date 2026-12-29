# Limitations

Augur is Tier 1. These are the edges, and what to do about them.

## What it does not do

- **Receivers in the global namespace.** `AUGUR024`. C# refuses an interceptor
  in the global namespace, and the interceptor is a part of the receiver's own
  type, so move the type into a namespace and opt into it.
- **Receivers that are not partial.** `AUGUR025`. The interceptor is emitted as
  a partial part of the receiver's containing type, so every level of the
  containing chain must be declared `partial`.
- **Instance methods with no parameterless constructor.** `AUGUR026`. Augur
  constructs the receiver in the compiler to run the method, so the
  constructor has to be public or internal; a struct always has one.
- **Private and file scoped methods.** `AUGUR015`. Augur runs the method from
  namespace `Augur.Internal.Execution`, so the method and every type that
  contains it have to be public or internal. A `file` scoped type is visible
  only in its own file, and the execution wrapper is another namespace.
- **Local functions.** `AUGUR021`. A function declared inside a statement is not a
  method declaration, so Roslyn cannot intercept it. Augur now reports the
  attribute instead of saying nothing.
- **Generic methods.** `AUGUR002`. Each frozen value is one concrete value;
  type arguments would need a value per instantiation.
- **Runtime arguments.** `AUGUR005`. Only literals, `const` values and enum
  members are evaluable. A call site that reads a runtime value is not frozen:
  it is reported as a warning and the original method answers it, unless the
  method declares a domain - see
  [lookup tables](getting-started.md#lookup-tables-for-runtime-arguments).
- **Wide domains.** `AUGUR011`. A domain is a table, and a table costs build
  time. Augur caps it at 4096 values, and the bounds have to be constants the
  parameter type can actually represent.
- **Custom return types.** `AUGUR003`. Tuples, structs, record structs and
  simple classes are written back as literals: a tuple as a tuple literal, a
  record struct as a constructor expression, a struct as an object initializer
  or a constructor expression, and a class as an object initializer over its
  public settable state, or - with no parameterless constructor - as a
  constructor expression over the head of its state, with any remaining
  settable members through an initializer. A record class freezes through its
  primary constructor. A class whose only constructors take parameters has no
  state a literal can reproduce from, and is reported as a serialization
  failure (`AUGUR008`). A type whose state a literal cannot reproduce - a
  private field, a get-only or privately set property, or a readonly member no
  constructor covers - is refused, and the diagnostic names the offending
  member. `decimal`, `char`, enums and the date and time types -
  `DateTime`, `TimeSpan`, `DateOnly`, `TimeOnly`, `DateTimeOffset` - round-trip
  exactly. Neither are multidimensional arrays: a rank 2 or higher array has no
  literal form, so it is refused before the generator tries to serialize it.
- **Frozen dictionaries without System.Collections.Immutable.** `AUGUR023`. A
  frozen `IReadOnlyDictionary<K, V>` or `ImmutableDictionary<K, V>` is written
  as an `ImmutableDictionary` literal, and a compilation that does not
  reference it could not compile the generated source, so the target is
  reported instead of frozen. A frozen list needs no reference: it is a
  collection expression the compiler types by the declaration.
- **Comparers on frozen collections.** A frozen collection keeps the comparer
  the method gave it. A well-known static - one of the six `StringComparer`
  comparers - is named in the literal: `new Dictionary<K, V>(...)`,
  `ImmutableDictionary<K, V>.Empty.WithComparers(...)`, or, for a set,
  `ImmutableHashSet<T>.Empty.WithComparer(...).Add(...)`. A custom comparer is
  frozen through the value surface like any other state. A comparer that is
  neither named nor freezable - one whose state a literal cannot reproduce - is
  refused by `AUGUR008`, which names the type, so a lookup never silently loses
  its comparison rule. A set with a comparer cannot be written as a collection
  expression, so it takes the named literal form instead; a set with the
  default comparer keeps the collection expression.
- **Sorted collections.** `SortedSet<T>`, `SortedDictionary<K, V>` and their
  immutable counterparts have no literal form, so `AUGUR003` refuses them
  before a comparer could surface: the comparer question only arises for the
  collections Augur can write back.
- **Very large frozen values.** `AUGUR004`. A frozen value is refused when it
  serialises to more than 8192 characters, or when a domain table serialises to
  more than 65536. Arrays, lists and dictionaries are frozen as
  literals written into the interceptor body, so each call gets its own instance
  and no caller can corrupt another's view.
- **Async methods.** A frozen method cannot be `async`: inside the compiler
  nothing awaits the task, so the value Augur would freeze is the state machine,
  not the result - and whatever the body does before its first await would run in
  the compiler process. `AUGUR018` refuses an async target at the attribute,
  before the wrapper is compiled or run, so nothing in the body executes.
- **Purity.** Augur does not check what a `[CompileTime]` method reads. The
  method is executed in the compiler and the result is written back as a literal,
  so a body that reads the clock, the file system, the environment, the network or
  a random number freezes a fact about the build machine. C# cannot prove that a
  method is pure, and a scan would only ever cover the body written at the
  attribute, not the helpers it calls. Purity is the author's responsibility - see
  the section below.
- **Compile time assets.** Augur freezes values, not files: there is no asset
  pipeline and none is planned. A `[CompileTime]` body that reads a file freezes
  the bytes as an ordinary value while they fit under the `AUGUR004` cap of 8192
  serialised characters - measured, 750 bytes of random data fit, 800 do not -
  and a missing file fails the build with `AUGUR007`. Assets belong at run time:
  ship them with `EmbeddedResource` or content files and read them with the
  platform's own mechanisms.
- **Targets inside a generic type.** `Box<int>.Twice(21)` is not an interceptable
  call, so a `[CompileTime]` method declared inside a generic type is collected,
  validated, and then produces nothing. `AUGUR022` reports it at the attribute
  instead of staying silent.

## Purity is the author's responsibility

Augur executes a target in the compiler and writes the result back into the
source, so a target that reads the clock, the file system, the environment, the
network or a random number freezes a fact about the build machine into every
binary built from it. Augur does not check for this, and it cannot honestly
claim to: C# has no way to prove that a method is pure, and a scan would only
ever cover the body written at the attribute, not the helpers that body calls.

The whole call graph is yours. If a target's result is to mean something on
every machine, nothing it reaches may read the machine - the clock, the file
system, the environment, the network, the console or a random number.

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

## The receiver's namespace has to be opted in

Interception is a compiler feature, not a library one. The interceptor Augur
emits lives in the receiver's own namespace, so that namespace has to be in
`InterceptorsNamespaces`, or the compiler rejects the generated code:

```text
error CS9137: The 'interceptors' feature is not enabled in this namespace. Add
'<InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>'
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
