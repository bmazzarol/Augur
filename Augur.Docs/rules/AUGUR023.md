# AUGUR023 - Frozen dictionaries need System.Collections.Immutable

**Severity:** error - the method is not frozen, and the build fails.

A `[CompileTime]` method declared to return `IReadOnlyDictionary<K, V>` or
`ImmutableDictionary<K, V>` is frozen as an `ImmutableDictionary` literal - a
chain of `Add` calls over the shared empty instance - so a caller cannot
mutate what the interceptor presented as frozen, whatever dictionary the body
returned. A collection expression cannot target `IReadOnlyDictionary`, which
is not constructible, so the dictionary keeps this literal shape.
`ImmutableDictionary` lives in `System.Collections.Immutable`, which a
compilation targeting netstandard2.0, netstandard2.1 or .NET Framework may not
reference. Without it the generated source could not compile, so the target is
reported instead of emitting code that fails inside the generated file.

A frozen list needs no reference of its own: it is frozen as a collection
expression, and the compiler selects the type from the declared return type -
a read-only array for `IReadOnlyList<T>` or `IReadOnlyCollection<T>`, the
declared frozen type for `ImmutableArray<T>`, `ImmutableList<T>` or
`ImmutableHashSet<T>`.

```text
error AUGUR023: [CompileTime] method 'Portions' returns a frozen dictionary,
which Augur writes as an ImmutableDictionary literal, but the compilation does
not reference System.Collections.Immutable
```

## Fix

Reference `System.Collections.Immutable`: it is part of the shared framework
from .NET Core 3.0 onward, so those targets need nothing, while
netstandard2.0, netstandard2.1 and .NET Framework need the package.

```xml
<ItemGroup>
  <PackageReference Include="System.Collections.Immutable" />
</ItemGroup>
```

Or declare the return type as the mutable dictionary the body builds -
`Dictionary<K, V>` - and Augur freezes that, as it always has.

## See also

- [AUGUR003](AUGUR003.md) - the return type cannot be written as a literal at all
- [Getting started](../articles/getting-started.md) - what a frozen collection looks like
- [Limitations](../articles/limitations.md) - what Augur freezes and what it does not
