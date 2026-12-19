# AUGUR012 - The target reads something outside the compilation

**Severity:** error - the method is not frozen, and the build fails.

```text
error AUGUR012: [CompileTime] method 'Year' cannot be frozen because
its body uses System.DateTime.Now. Augur runs the method in the compiler and
writes the result into the source, so the frozen value would be a fact about
the machine that built the code.
```

## Why this is a problem

Augur calls your method while the compiler is running, then bakes whatever it
returns into the file it generates. That is fine for `2 + 3`, which is `5`
wherever it is computed. It is not fine for a value that changes with the
machine, the clock or the file system.

A target that reads the clock produces a value that is true on the build agent
and quietly wrong everywhere else, and nothing in the source says so. This is
the one class of `[CompileTime]` method where Augur can give the wrong answer
without any warning, so it refuses the method before it runs it.

## What is rejected

Augur checks the code written inside the annotated method and looks for calls to
these members:

| Reads | Types |
| --- | --- |
| The clock | `System.DateTime.Now`, `System.DateTime.UtcNow`, `System.DateTimeOffset.Now`, `System.DateTimeOffset.UtcNow` |
| Randomness | `System.Random`, `System.Guid.NewGuid` |
| The file system | `System.IO.File`, `System.IO.Directory`, `System.IO.FileInfo`, `System.IO.StreamReader`, `System.IO.StreamWriter` |
| The process | `System.Environment`, `System.Console` |
| The network | `System.Net.Http.HttpClient` |
| Time and threading | `System.Diagnostics.Stopwatch`, `System.Threading.Thread`, `System.Diagnostics.Process` |

The check is on the names you wrote, not on the code they reach. A `[CompileTime]`
method that calls your own helper which reads `DateTime.Now` is not rejected;
Augur does not walk the call graph.

```csharp
[CompileTime]
public static int Year() => Stamp().Year;   // passes, but Stamp() reads the clock

private static DateTime Stamp() => DateTime.Now;
```

That is deliberate. C# has no way to prove that a method is pure, so a deeper
scan would not be a proof either - it would be a second guess, made slower. Augur
reports what it can see and states the rest as a rule.

If you want the check to reach a helper, annotate the helper. An annotated method
is a target, every target in the compilation is validated before any of them run,
so a helper that reads the clock fails the build instead of feeding a value to the
method that called it.

Two details make the shallow scan stronger than it looks.

`nameof` is not a read. The compiler turns `nameof(System.DateTime.Now)` into the
string `"Now"` without touching the clock, so Augur does not treat the operand as
a side effect.

A refused body cannot run through an accepted one. A `[CompileTime]` method is
allowed to call another `[CompileTime]` method, and the wrapper Augur compiles
calls the real method, so an accepted target could execute a rejected target's
code before the diagnostic reached it. Augur validates every target in the
compilation first and runs none of them if any target is refused.

```csharp
[CompileTime]
public static int A() => B();                       // nothing unsafe on its own

[CompileTime]
public static int B() => DateTime.Now.Year;         // AUGUR012
```

`B` is refused, so `A` is never executed either, and the clock is never read in
the compiler.

## What to write instead

Put the value in the source as a literal, or compute it from arguments.

```csharp
[CompileTime]
public static int ContractYear() => 2024;          // a fact about the code
```

If the value genuinely depends on the machine, it belongs at runtime, and you
should simply leave the method alone:

```csharp
public static int CurrentYear() => DateTime.Now.Year;   // no attribute
```

## A note on the build log

`System.Console` is on the list. A `[CompileTime]` method that prints to the
console prints while the compiler is running, which is invisible in the source
and surprising in the build log. It is not a wrong value, but it is a side
effect the reader cannot see, so Augur rejects it rather than letting it happen
quietly.

## See also

- [AUGUR007](AUGUR007.md) - the method ran in the compiler and threw
- [Limitations](../articles/limitations.md) - the size limits on a frozen domain
