![Augur](augur-icon.png)

# Augur

**Run C# at compile time, ship the frozen result.**

A source generator that executes `[CompileTime]` methods during the build and rewrites every call site with the value they returned, using C# 12 interceptors, so the work happens once in the compiler instead of at runtime.

[![Nuget](https://img.shields.io/nuget/v/Augur)](https://www.nuget.org/packages/Augur/) [![Coverage](https://sonarcloud.io/api/project_badges/measure?project=bmazzarol_Augur&metric=coverage)](https://sonarcloud.io/summary/new_code?id=bmazzarol_Augur) [![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=bmazzarol_Augur&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=bmazzarol_Augur) [![CD Build](https://github.com/bmazzarol/Augur/actions/workflows/cd-build.yml/badge.svg)](https://github.com/bmazzarol/Augur/actions/workflows/cd-build.yml) [![Check Markdown](https://github.com/bmazzarol/Augur/actions/workflows/check-markdown.yml/badge.svg)](https://github.com/bmazzarol/Augur/actions/workflows/check-markdown.yml)

[:running: **_Getting Started_**](https://bmazzarol.github.io/Augur/articles/getting-started.html) | [:books: **_Documentation_**](https://bmazzarol.github.io/Augur/)

## Why?

Some values are known before a program ever runs: lookup tables, generated
strings, fixed configuration. Computing them at startup costs time in every
process, and pasting them into source by hand is error prone.

Augur computes them once, at compile time, and bakes the answers into the
binary. The `[CompileTime]` method stays in your source; C# 12 interceptors replace
the calls with the frozen values.

## Quick example

```csharp
using Augur;

[CompileTime]
static int Add(int a, int b) => a + b;

Console.WriteLine(Add(2, 3)); // prints 5; Add never runs
```

The package enables the required interceptor namespace automatically. With a
`ProjectReference` instead of the package, add:

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>
```

## Documentation

The full docs live at [bmazzarol.github.io/Augur](https://bmazzarol.github.io/Augur/):
how the generator works, which types it can freeze, every diagnostic, and the
limits of the current release.

The [roadmap](https://bmazzarol.github.io/Augur/articles/roadmap.html) is the
measured ceiling of C# 12 interceptors: what a call site can be rewritten, what
cannot, and what Augur builds next because of it.

## Prior art

Augur stands on the work of
[Comptime](https://github.com/sebastienros/comptime), which executes
`[Comptime]` methods at build time and emits interceptors for the call sites.
The idea, the attribute shape and the interceptor mechanism all came from there.
The [prior art page](https://bmazzarol.github.io/Augur/articles/prior-art.html)
spells out where the two differ, and where Comptime is the better choice.
