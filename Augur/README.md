![Augur](https://raw.githubusercontent.com/bmazzarol/Augur/main/augur-icon-small.png)

# Augur

**Run C# at compile time, ship the frozen result.**

A source generator that executes `[CompileTime]` methods during the build and rewrites every call site with the value they returned, using C# 12 interceptors, so the work happens once in the compiler instead of at runtime.

[![Nuget](https://img.shields.io/nuget/v/Augur)](https://www.nuget.org/packages/Augur/)

```shell
dotnet add package Augur
```

[Getting started](https://bmazzarol.github.io/Augur/articles/getting-started.html) - [Full documentation](https://bmazzarol.github.io/Augur/)

## How it works

1. The generator finds every method marked with `[CompileTime]`, static or
   instance, on classes, structs, record classes and interfaces.
2. Each call with constant arguments is executed in the compiler process. An
   instance method is run on a fresh receiver the compiler constructs.
3. The results are serialized back into C# source as literals and stored in
   generated fields.
4. The interceptor is emitted as a partial part of the receiver's own type, in
   the receiver's namespace, carrying `InterceptsLocationAttribute` entries
   pointing at each call site, so the compiler routes the call to the frozen
   value.

The original method stays in your source. A method without a domain is never
called at runtime; a method with a domain is called only for arguments outside
the domain.

## Installation

The interceptor is a part of the receiver's type, so the receiver must be
declared `partial` and its namespace must be opted in to interceptors:

```xml
<PropertyGroup>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>
</PropertyGroup>
```

C# 12 or later is required.

## Scope

Supported:

- `[CompileTime]` on static and instance methods of partial classes, structs,
  record classes and interfaces; an instance receiver needs an accessible
  parameterless constructor (`AUGUR026`).
- Constant arguments: literals, `const` values, enum members and expressions
  of those.
- Return types: primitives, `string`, `char`, `DateTime`, `TimeSpan`,
  `DateOnly`, `TimeOnly`, `DateTimeOffset`, tuples, structs, record structs,
  record classes and classes whose state is all serializable, and arrays,
  lists and dictionaries of those. A tuple freezes as a tuple literal, a
  record struct as a constructor expression, a struct as an object initializer
  or a constructor expression, and a class as an object initializer over its
  public settable state, or - with no parameterless constructor - as a
  constructor expression over the head of its state with an initializer for
  the rest; `AUGUR003` names the member a literal cannot reproduce. A read-only
  list declaration - `IReadOnlyList<T>` or `IReadOnlyCollection<T>` - or a
  frozen list or set type freezes as a collection expression the compiler types
  by the declaration; a frozen dictionary declaration -
  `IReadOnlyDictionary<K, V>` or `ImmutableDictionary<K, V>` - freezes as an
  `ImmutableDictionary` literal; a compilation without
  `System.Collections.Immutable` is reported by `AUGUR023`. A frozen
  collection keeps the comparer the method gave it: a well-known static is
  named in the literal, a custom comparer freezes through the value surface,
  and one that is neither is refused.
- `[CompileTime(min, max)]`, a declared domain of arguments that builds an
  indexed lookup table for call sites Augur cannot freeze.

Not supported yet:

- Generic methods (`AUGUR002`).
- Async methods (`AUGUR018`).
- Custom return types whose state a literal cannot reproduce: private fields,
  get-only or privately set properties, and a readonly member no constructor
  covers (`AUGUR003`, `AUGUR008`).
- A frozen value larger than 8192 characters, or a domain table larger than
  65536 (`AUGUR004`).
- A domain wider than 4096 values, or one on a method with more than one
  parameter (`AUGUR011`).
- Call arguments computed at runtime (`AUGUR005`), unless the method has a
  domain, which answers those calls from a generated table.

## Prior art

The compile-time execution idea, and the interceptor mechanism Augur uses,
come from [Comptime](https://github.com/sebastienros/comptime). Read that
project first if you want the concept from its origin, or if you need generic
methods.
