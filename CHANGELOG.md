# Changelog

All notable changes to Augur are recorded here. Each release is also published
as a [GitHub release](https://github.com/bmazzarol/Augur/releases) and pushed
to [NuGet](https://www.nuget.org/packages/Augur).

## 0.1.0-beta.1 - 17 December 2026

First release.

* `[CompileTime]` marks a static method whose result is computed at compile time.
  Each call site with constant arguments is replaced by an interceptor that
  returns the frozen value.
* Supported return types are the primitives, `string`, `char`, nullable
  versions of them, and `List<T>` / `IReadOnlyList<T>` / `Dictionary<K, V>` of
  those. Arrays are rejected with `AUGUR004` because a frozen array is a
  mutable static shared by every call site.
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
