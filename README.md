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
the calls with the frozen values. A method with a domain answers calls inside the
range from a generated table and falls back to the real method outside it.

## Quick example

```csharp
using Augur;

namespace Cases;

public static partial class Calculator
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;
}

Console.WriteLine(Calculator.Add(2, 3)); // prints 5; Add never runs
```

The interceptor Augur emits is a partial part of the receiver's own type, so the
receiver must be declared `partial`, and its namespace has to be opted in to
interceptors:

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>
```

Instance methods freeze too: Augur constructs the receiver in the compiler, so
the type needs an accessible parameterless constructor (`AUGUR026`).

## Domains

A domain turns a method into a table. Augur evaluates the method once per value
in the range and emits the results as a static array, so the interceptor answers
the call with an indexed lookup even when the argument is only known at runtime.

```csharp
using Augur;

Console.WriteLine(Text.Pad(readLineLength())); // readLineLength() is runtime data

namespace Cases;

public static partial class Text
{
    [CompileTime(0, 255)]
    public static string Pad(int n) => new string('0', n);
}
```

A domain lives on a method of a class, not on a local function: Augur freezes
methods, and a function declared inside a statement is not one. Arguments
outside the domain fall back to the real method, so a narrow domain is safe. A
domain needs exactly one integral parameter, constant bounds the parameter type
can hold, and at most 4096 values; anything else is reported by `AUGUR011`.

## Compile-time rewriting

Freezing replaces a call with a value. Rewriting replaces _syntax_: a stub
attributed `[CompileTimeRewrite]` unfolds its call sites over a frozen domain,
and the containing method is re-emitted with the calls replaced. Augur injects
the ready-made stubs - `Unroll` unrolls into statements, `UnrollTable` into a
comptime lookup table - so the proving example runs with zero declaration:

```csharp
using System;
using Augur;
using static Augur.Unrolls;

namespace Cases;

public static partial class Program
{
    [CompileTime]
    public static int[] Seeds() => [1, 2, 3];

    public static void Run()
    {
        var total = 0;
        Unroll(Seeds(), value => total += value);
        Console.WriteLine(total); // prints 6; the loop was unrolled at build time
    }
}
```

A declared stub still works, and stays the way to a custom name or shape - the
two coexist: a member of the receiver shadows the imported type, so
`Program.Unroll` and `Unrolls.Unroll` never collide.

Only direct calls reach the rewritten body: `Action run = Program.Run; run();`
captures the method, not the call site, and prints `0` - the original method
and its stub body run instead.

A stub's call sites unfold through a **rewriter**: the attribute names a static
method that takes the template as syntax with the frozen values and returns the
syntax to emit. That makes the shape the consumer's to write - and it means the
consumer needs the Roslyn references on its path, which the injected rewriters
in `Augur.Unrolls` already demonstrate.

The kernel is general - any attributed stub unfolds - and every refusal is a
diagnostic: [the rewriting docs](https://bmazzarol.github.io/Augur/articles/compile-time-rewriting.html).

## Documentation

The full docs live at [bmazzarol.github.io/Augur](https://bmazzarol.github.io/Augur/):
how the generator works, which types it can freeze, every diagnostic, and the
limits of the current release.

The [issue tracker](https://github.com/bmazzarol/Augur/issues) is the roadmap:
the queue is sequenced by milestone, and every issue carries its own exit
criteria.

## Prior art

Augur stands on the work of
[Comptime](https://github.com/sebastienros/comptime), which executes
`[Comptime]` methods at build time and emits interceptors for the call sites.
The idea, the attribute shape and the interceptor mechanism all came from there.
The [prior art page](https://bmazzarol.github.io/Augur/articles/prior-art.html)
spells out where the two differ, and where Comptime is the better choice.
