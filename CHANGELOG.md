# Changelog

All notable changes to Augur are recorded here. Each release is also published
as a [GitHub release](https://github.com/bmazzarol/Augur/releases) and pushed
to [NuGet](https://www.nuget.org/packages/Augur).

## Unreleased

* Compile-time rewriting. Augur rewrites syntax at compile time: a stub whose
  first parameter carries `[CompileTimeRewrite]` unfolds its call sites over a
  frozen domain - a `[CompileTime]` method call or a `static readonly` field -
  and the containing method is re-emitted with the calls replaced, intercepted
  as a part of the receiver's own partial type. The kernel is keyed off the
  attribute, never the stub's name; `Unroll` is the proving implementation, in
  both template shapes: an `Action<T>` template on a void stub unrolls into
  statements, and a `Func<T, N>` template on a value-returning stub unrolls
  into expressions - a comptime lookup table, a collection expression whose
  elements are the lambda applied to each frozen value. The template can
  reference the method's locals, because the re-emitted body *is* the method,
  and calls to other `[CompileTime]` methods inside a rewritten body keep
  freezing. Generic and async containing methods are supported. The rules are
  enforced and every refusal is named: `AUGUR027` a broken link or rewriter,
  `AUGUR028` a domain that is not iterable, `AUGUR029` no template, `AUGUR030`
  a containing method that cannot carry the rewrite, `AUGUR031` a domain the
  compiler could not evaluate, `AUGUR032` a stub that is never called - except
  the injected ready-made stub, whose uncalled state is normal - `AUGUR033` a
  reference that cannot be intercepted.
* Ready-made unrolls. Augur injects `Augur.Unrolls` - `Unroll` unrolls a call
  site into statements, `UnrollTable` into a comptime lookup table - so the
  proving example runs with zero declaration. The shapes carry distinct names:
  an expression-bodied lambda prefers `Func<T, N>`, and overloads of one name
  would bind a statement-shaped call to the table shape. A declared stub still
  works alongside - a member of the receiver shadows the imported type.
* The rewriter is the extension point. `[CompileTimeRewrite]` names a static
  method on the stub's containing type that takes the template as syntax along
  with the frozen values and returns the syntax to emit; Augur compiles and
  invokes it through the same wrapper machinery the freeze path uses, and
  splices what it returns. The return type is the shape: `BlockSyntax` for an
  `Action<T>` stub, `ExpressionSyntax` for a `Func<T, N>` one. There is one
  rewriter per stub, so a different body means a different stub and rewriter
  pair. A rewriter is written against Roslyn, so the consumer needs the Roslyn
  references on its path; the injected rewriters in `Augur.Unrolls` are the
  reference implementations to delegate to.
* Well-known duck-typed round-trip shapes freeze. A `[CompileTime]` method
  returning a type with a static `Parse(string)` that rebuilds the type, or a
  static `TryParse(string, out T)` or `TryParse(string, IFormatProvider?,
  out T)`, freezes through that signature without any BCL interface: `Version`
  needs no `IParsable`, and a user struct gets the same path without
  committing to a contract. The precedence a probe on the real compiler
  settled: `Parse(string)` first, then the `IParsable` `TryParse` form, then
  the plain `TryParse` form, then the UTF-8 byte contract - so the parse
  contracts are one instance of the shape family, and an `IParsable` type with
  no `Parse(string)` now freezes through its `TryParse` form instead of
  falling back to its state. A `TryParse`-form value freezes as a call to a
  per-type helper the receiver's generated part carries, and a shape that
  fails, or whose candidates disagree about the frozen value, is refused by
  `AUGUR008`, naming every candidate instead of silently picking one. A
  `Parse(string)` that rebuilds another type, and a generic `TryParse<T>`,
  are not shape members.
* Parse contracts freeze. A `[CompileTime]` method returning a type that
  round-trips through a parse contract is frozen through that contract: a type
  carrying a static `Parse(string)` - `Guid`, `IntPtr`, `UIntPtr`, `Half`,
  `Int128`, `UInt128`, `BigInteger`, `NFloat`, `Version` - freezes as
  `T.Parse("...")`, and a type whose only parse path is the contract's UTF-8
  bytes - `Rune` - freezes as a call to a parse helper the generated code
  carries, because a static abstract interface member can only be accessed on
  a type parameter. Every value is probed before its literal is written: a
  value that does not round-trip - `NFloat` infinity - is refused by
  `AUGUR008` instead of mis-rendered. The date and time types keep their
  bespoke tick literals, and a struct with a parse-contract member - a `Guid`
  field - now freezes through the member's own literal.
* Interceptors are partial parts of the receiver's own type. The generated
  interceptor used to be a private static class in a central `Augur.Interceptors`
  namespace, opted in by the package's `build/Augur.props`; it is now a `partial`
  part of the receiver's containing type, in the receiver's namespace, so the
  consumer adds that namespace to `InterceptorsNamespaces` and the frozen field
  and interceptor live on the type they freeze. Instance methods freeze too:
  the compiler constructs a fresh receiver and runs the method on it, so an
  instance target needs an accessible parameterless constructor (`AUGUR026`);
  structs always have one. Three new diagnostics guard the shape: `AUGUR024`
  refuses a receiver in the global namespace - C# forbids an interceptor there -
  `AUGUR025` refuses a containing type that is not declared partial, and
  `AUGUR026` refuses an instance target the wrapper cannot construct. `AUGUR001`
  is retired: a method no longer has to be static, and the receiver may be a
  class, struct, record class or interface.
* Frozen collections keep the user's comparer. A `[CompileTime]` method that
  builds a `Dictionary<K, V>`, `ImmutableDictionary<K, V>` or
  `ImmutableHashSet<T>` with a comparer freezes the comparer into the literal:
  a well-known static - one of the six `StringComparer` comparers - is named by
  instance identity, a custom comparer is frozen through the value surface like
  any other state, and one that is neither is refused by `AUGUR008`, which
  names the type. A frozen set with a comparer takes the
  `ImmutableHashSet<T>.Empty.WithComparer(...).Add(...)` form, because a
  collection expression carries no comparer; a set with the default comparer
  keeps the collection expression. `HashSet<T>` and the sorted collections
  have no literal form and stay refused by `AUGUR003`.
* Constructor-only classes and record classes freeze. A `[CompileTime]` method
  returning a class with no parameterless constructor is frozen as a
  constructor expression: a public constructor whose parameters match the
  class's state members by name, in declaration order, reproduces them as
  `new C(args)`, and any remaining settable members go through an object
  initializer. A record class freezes through its primary constructor. A
  readonly field on a class is no longer hidden state - a constructor
  reproduces it, as with a struct. A class whose state no constructor can
  reproduce is refused by `AUGUR003`, which names the member it could not
  place.
* Tuples, structs and classes freeze. A `[CompileTime]` method returning a
  tuple, a struct, a record struct or a simple class is frozen as a literal:
  a tuple as a tuple literal, a record struct as a constructor expression, a
  struct as an object initializer or a constructor expression, and a class as
  an object initializer over its public settable state, or - with no
  parameterless constructor - as a constructor expression. `AUGUR003` now names
  the member a literal cannot reproduce - a private field, a get-only property,
  instead of refusing the whole type. A frozen mutable value - a class, or a
  struct with mutable fields - gets its own literal at each call site; an
  immutable one - a readonly record struct, a tuple of immutable items - is
  shared.
* Frozen collections freeze as collection expressions. A `[CompileTime]`
  method declared to return a read-only collection - `IReadOnlyList<T>`,
  `IReadOnlyCollection<T>` or `IReadOnlyDictionary<K, V>` - or one of the
  frozen collection types - `ImmutableArray<T>`, `ImmutableList<T>`,
  `ImmutableHashSet<T>` or `ImmutableDictionary<K, V>` - is frozen as a
  collection expression at each call site, and the compiler selects the type
  from the declaration: a read-only list declaration freezes as a read-only
  array, and a frozen collection declaration freezes as itself. A body that
  already returned one of the frozen collection types freezes through the
  same paths instead of `AUGUR003`. A frozen dictionary keeps the
  `ImmutableDictionary` literal shape, because a collection expression
  cannot target `IReadOnlyDictionary`, which is not constructible: a
  compilation without `System.Collections.Immutable`, as a netstandard2.0,
  netstandard2.1 or .NET Framework host may have, is reported by the new
  `AUGUR023` instead of generating source that cannot compile. The
  immutability is the outer collection's - nested collections inside it stay
  mutable - and each call site still gets its own instance, except an empty
  frozen dictionary, which is the shared immutable `ImmutableDictionary.Empty`:
  nothing to corrupt.
* Enums freeze. A `[CompileTime]` method returning an enum is frozen to the
  member name at each call site, so `WhichMode(3)` becomes `Mode.On` in the
  generated source. A value that names no member - a cast, or a combination of
  flags - is written as a cast of its underlying value, and a member declared
  with a keyword name keeps its `@` escape. `AUGUR003` now lists enums among
  the supported return types.
* Async `[CompileTime]` targets are refused with `AUGUR018` at the attribute,
  before the wrapper is compiled or run, so nothing in the body executes.
  Nothing awaits the task inside the compiler, so the value Augur would freeze
  is the state machine, not the result - and before this, an async body that
  touched the file system did so during the build. Keep the method synchronous,
  or drop the attribute and let it run at runtime.
* `dotnet pack` now fails loudly when `Firebreak.dll` is not staged beside the
  generator. A package without its private dependency installs, restores, and
  builds: the compiler reports `CS8785` as a warning, the program runs, and
  nothing is frozen. The guard inspects the payload that will actually be
  packed, so a broken reference or a pack without a build is refused instead of
  shipped. A test installs the packed package into a scratch project and proves
  the call is intercepted.
* Arrays freeze. A frozen array or list is written into the interceptor body as
  a literal, so each call gets its own instance instead of one mutable static
  shared by every call site. `AUGUR004` no longer rejects arrays.
* `AUGUR004` now reports a frozen value that serialises to more than 8192
  characters. Anything larger makes the generated file slower to compile than
  the code it replaces.
* Hint names for overloads of the same method include the parameter types, so a
  compilation with `Add(int, int)` and `Add(string, string)` generates both
  interceptors instead of dropping the second one with `FB0002`.
* Projects that use top-level statements execute `[CompileTime]` methods again.
  The throwaway wrapper compilation was emitted as a library, which the compiler
  rejects for a host that uses top-level statements (`CS8805`), so every frozen
  method in such a project failed with `AUGUR006`.
* `[CompileTime]` methods can declare a domain: `[CompileTime(min, max)]` turns
  a method with one integral parameter into a lookup table. The generator
  evaluates the method once per value in the range, emits the results as a
  static array, and intercepts the call with an indexed lookup, so call sites
  with runtime arguments are frozen too. Arguments outside the domain fall back
  to the real method.
* A domain is capped at 4096 values, and a table that serialises to more than
  65536 characters is refused. Empty, inverted, over-wide and non-indexable
  domains are reported by the new `AUGUR011` instead of hanging the compiler.
* Domain bounds are read as constants from the semantic model, so
  `[CompileTime(0, Upper)]` with `const int Upper = 3` builds the four value
  table it declares. Bounds the parameter type cannot represent, such as
  `(-1, 1)` on a `byte`, are rejected by `AUGUR011` rather than generating a
  table with an entry the type cannot hold.
* `[global::Augur.CompileTime(0, 3)]` carries its domain. The generator reads
  the attribute the compiler matched instead of searching for the written name,
  so a qualified or aliased attribute no longer looks like a domain-free method.
* Multidimensional arrays are refused with `AUGUR003` before the generator tries
  to serialize them, so one such method no longer takes down every
  `[CompileTime]` interceptor in the compilation with `AD0001`.
* When two targets normalize to the same generated file name - namespace `A.B`
  and namespace `A_B` both read as `A_B` - the hint name gets a hash of the full
  signature, so both interceptors are emitted.
* A domain whose result is mutable - an array, a list, a dictionary - cannot
  share one instance between call sites, so it is emitted as a `switch` over the
  domain rather than a table. Out-of-domain arguments still fall back to the
  original method.
* `AUGUR015` reports a `[CompileTime]` method the generated code cannot reach.
  A private, protected, private protected or `file` scoped target used to fail
  as `AUGUR006` with `CS0122` quoted from a file nobody wrote. The generator now
  checks the target and every type containing it before it compiles anything, and
  names the offending symbol at the attribute.
* `AUGUR021` reports a `[CompileTime]` attribute on a local function. Roslyn
  intercepts calls to methods declared on a type, so a function inside a statement
  has nothing to intercept. It used to be collected and ignored in silence.
* `AUGUR022` reports a `[CompileTime]` target with no call site the generator can
  intercept - a method nobody calls, or one whose calls never match the collected
  declaration, as with a target declared inside a generic type.
* Frozen numbers are checked bit for bit. `FrozenNumbersRoundTripBitForBit` runs a
  real consumer project and compares the literal written into the interceptor with
  the value the compiler computes at run time for a subnormal `double`, a 28 digit
  `decimal`, a subnormal `float` and a non-ASCII `char`.

## 0.1.0-beta.1 - 17 December 2026

First release.

* `[CompileTime]` marks a static method whose result is computed at compile time.
  Each call site with constant arguments is replaced by an interceptor that
  returns the frozen value.
* Supported return types are the primitives, `string`, `char`, nullable
  versions of them, and `List<T>` / `IReadOnlyList<T>` / `Dictionary<K, V>` of
  those.
* Invalid declarations, runtime arguments and failed compile-time execution
  are reported as located diagnostics (`AUGUR001` to `AUGUR010`) instead of
  crashing the compiler with `AD0001`. Diagnostics are routed through
  [Firebreak](https://github.com/bmazzarol/Firebreak).
* The package ships `build/Augur.props`, which adds `Augur.Interceptors` to
  `InterceptorsNamespaces` for consumers.
* `Firebreak.dll` is packed into the analyzer folder next to `Augur.dll`. A
  generator cannot load a dependency the compiler process has not loaded, so
  the package that only carried `Augur.dll` failed with `CS8784`.
* The documentation credits
  [Comptime](https://github.com/sebastienros/comptime) as the prior art this
  generator builds on.
