# AUGUR023 - Read-only collections need System.Collections.Immutable

**Severity:** error - the method is not frozen, and the build fails.

A `[CompileTime]` method declared to return `IReadOnlyList<T>` or
`IReadOnlyDictionary<K, V>` is frozen as an immutable literal - an
`ImmutableArray` or an `ImmutableDictionary` - so a caller cannot mutate what
the interceptor presented as frozen, whatever mutable collection the body
returned. Both types live in `System.Collections.Immutable`, which a
compilation targeting netstandard2.0 or .NET Framework may not reference.
Without them the generated source could not compile, so the target is reported
instead of emitting code that fails inside the generated file.

```text
error AUGUR023: [CompileTime] method 'Tags' returns a read-only collection,
which Augur freezes as an immutable literal, but the compilation does not
reference System.Collections.Immutable.ImmutableArray<T>
```

## Fix

Reference `System.Collections.Immutable`: it is part of the shared framework
from .NET Standard 2.1 and .NET Core onward, so a modern target framework
needs nothing, and an older one needs the package.

```xml
<ItemGroup>
  <PackageReference Include="System.Collections.Immutable" />
</ItemGroup>
```

Or declare the return type as the mutable collection the body builds -
`List<T>` or `Dictionary<K, V>` - and Augur freezes that, as it always has.

## See also

- [AUGUR003](AUGUR003.md) - the return type cannot be written as a literal at all
- [Getting started](../articles/getting-started.md) - what a frozen collection looks like
- [Limitations](../articles/limitations.md) - what Augur freezes and what it does not
