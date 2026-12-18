# Roadmap

Augur's ceiling is set by C# 12 interceptors, not by Augur. Everything below
was measured against a real compiler, not guessed. Each row is a probe that
either produced a frozen value or produced a Roslyn error.

The plan is broken into numbered issues, and the issues are sequenced in the
[worklist](worklist.md).

## The measured ceiling

A call is interceptable when `SemanticModel.GetInterceptableLocation(invocation)`
returns a location and the generated interceptor's signature matches the target
exactly. Roslyn then rewrites that one call site.

| Target | Interceptable | Evidence |
| --- | --- | --- |
| Static ordinary method | yes | `Add(1, 2)` → `42` |
| Nested calls, inner and outer | yes | `Add(Add(1, 1), 2)` → both sites rewritten |
| Calls inside lambdas and LINQ bodies | yes | `Select(x => Double(x))` → `99,99,99` |
| Field and property initialisers | yes | `static int[] Table = Sq(3);` rewritten |
| Calls in another file | yes | location hash, not name, is the match |
| Generic method, concrete type args at the call site | yes | `Echo(5)` frozen by `int Echo(int x)` |
| Generic method, generic interceptor | yes | `T Echo<T>(T x)` matched `Echo(5)` |
| Generic method, type args from an enclosing type parameter | no | `CS9144`, `P.Echo<T>(T)` vs `Echo(int)` |
| `out` parameter | yes | signature must keep `out` |
| `ref` / `in` parameter | yes | both work |
| Optional parameter, omitted at the call site | yes | Roslyn passes the default value to the interceptor |
| `params` array | yes, array form only | `Concat(params string[])` matches `Concat(string[] parts)`; arity expansion gives `CS9144` |
| `async` method returning `Task<T>` | yes | interceptor returns `Task.FromResult(value)` |
| Instance method | **no** | `CS9148: Interceptor must have a 'this' parameter matching parameter 'R this'` |
| Extension method | **no** | same `CS9148`; the receiver is treated as `this` |
| Constructor, property access, operator, method reference | **no** | `GetInterceptableLocation` returns null; not an invocation |
| Private or nested-private types in the signature | **no** | `CS0122`, the interceptor cannot name them |

Useful second-order facts:

- The interceptor's **name does not have to match** the target's name. Only the
  location hash matters. That frees the generator to emit one uniquely named
  interceptor per call site without confusing the user.
- **One method can carry many attributes.** 300 call sites of `Add` collapsed
  into a single interceptor with 300 `InterceptsLocationAttribute` entries,
  built in under four seconds.
- The interceptor body is **ordinary C#**. Loops, LINQ and helper functions are
  all legal. Interception is not limited to pasting a constant; it can emit
  specialised code.
- The interceptor must live in a namespace listed in `InterceptorsNamespaces`,
  must be an ordinary member method, cannot be in the global namespace, and
  cannot be `UnmanagedCallersOnly`.

## 1. Widen the value surface

The current serializer stops at primitives, `string`, `char`, nullables and
collections of those. The ceiling is much wider: any value that can be written
as a C# expression can be frozen.

Arrays freeze now. A frozen array is written as a literal inside the interceptor
body instead of into a shared static, so each call builds its own instance and a
caller who writes to it changes nothing but their own copy. Lists are handled the
same way. The literal is written once per distinct argument list, not once per
call site, so the generated file is no bigger than it was.

Enums, tuples, structs, `DateTime`, `TimeSpan` and
`IReadOnlyList<T>` are all expressible as expressions. The blocker is
accessibility, not capability: a private nested type in the target signature
cannot be referenced from the generated interceptor. `AUGUR015` now names the
symbol that is out of reach instead of leaving `CS0122` to fail inside the
generated file.

1. **Overloads collide on the hint name.** Fixed. The hint name used to be
   `{TypeName}.{MethodName}.CompileTime.g.cs`, so two overloads of the same method
   produce the same name and Firebreak's `HintNameRegistry` drops the second:

   ```text
   error FB0002: Calculator.Add.CompileTime.g.cs would be generated more than
   once, so the second one was skipped
   ```

   The second overload is silently never frozen. Hint names now fall back to
   the qualified name plus the parameter types when the short name is taken.
2. **Nested types collide in the generated class name.** Not a problem in the
   end. `AugurTarget.TypeName` is `containingType.Name`, so two `Calculator`
   types in different outer types both render into `Calculator_Add`, but the
   generated type is `file static class`, which is scoped to its own file, so
   the two files coexist.
3. **Accessibility was discovered by accident.** Fixed. A private, protected or
   file scoped target used to produce `CS0122` inside the generated file rather
   than an Augur diagnostic. `AUGUR015` is reported at the attribute now, before
   the generator compiles anything.
4. **Collections are frozen as literals.** `AUGUR004` is now a size guard rather
   than a ban: a frozen value that serialises to more than 8192 characters is
   refused. Anything larger makes the generated file slower to compile than the
   code it replaces.
5. **Enums, `DateTime`, `TimeSpan`, `decimal`, tuples and structs are all
   rejected today** with `AUGUR003`, even though each is writable as an
   expression.

## 2. Make compile-time execution cheap

Every frozen target compiles the host compilation with an extra wrapper, emits a
PE to a memory stream, loads it and calls the wrapper.

Measured on a five-method console project with the compiler warm: 1.7 seconds
without Augur, 2.7 seconds with it. The overhead is roughly a second, and it is
mostly fixed cost. One target costs about the same as twenty; the marginal cost
of a second target is around 55 milliseconds. Heavy bodies are different: 25
targets with a 200,000-iteration loop inside each took 6.4 seconds, which is
the target's own work being done inside the compiler.

**Issues.**

1. **Side effects run inside the compiler.** Fixed by `AUGUR012`. There was no
   purity check: a `[CompileTime]` method that writes a file wrote it during the
   build. The probe confirmed it - the file existed after `dotnet build`, before
   the program was run. The generator now reads the body of every target before it
   compiles anything and rejects the calls that reach outside the compilation.
2. **Argument keys are textual.** `5` and `2 + 3` group correctly because
   `FindVariableReference` walks literal trees, but the key is the expression
   text. Two spellings of one value can produce two keys, two wrapper calls and
   two cached fields.
3. **Nothing survives a rebuild.** Every build re-emits and re-executes every
   target. Roslyn's incremental caching only helps when the target symbol and
   the invocation list are byte-identical.
4. **Non-round-trippable values are frozen silently.** A `double` whose literal
   does not reproduce the same value at runtime is baked in without warning.
5. **The execution machinery is a private dependency of the generator.**
   `Firebreak.dll` has to travel in the analyzer folder next to `Augur.dll`, or
   the generator dies with `CS8785`. The packaging target that copies it is
   easy to break, and the failure is a warning, not an error, so the build
   succeeds and nothing is frozen.
6. **A call site Augur cannot freeze stops the build.** `AUGUR005` is an error,
   so one runtime argument on an otherwise frozen method is enough to fail the
   compilation. A self-recursive target is the clearest case: `Value(n - 1)`
   inside the body is a call with a non-constant argument, so a method that
   calls itself cannot be frozen without a domain. `SelfRecursiveTargetIsRejected`
   pins this. The fix is a decision, not a bug: either `AUGUR005` becomes a
   warning and the call runs normally, or Augur keeps refusing mixed call sites.
   Domain targets are the escape hatch - see section 3.

## 3. Generate code, not just values

**Shipped.** A `[CompileTime]` method called with runtime arguments cannot be
folded, but it can be specialised: evaluate it over a bounded domain at build
time, emit the table, and emit an indexed lookup at the call site.

```csharp
[CompileTime(0, 255)]
static string Pad(int n) => new string('0', n);

Console.WriteLine(Pad(lineLength));   // lineLength is runtime data
```

The call site becomes a table lookup. The function is evaluated 256 times in the
compiler and never at runtime. That is the closest C# can get to Zig's
`comptime`: not "run anything during compilation", but "run the part that is
known, and generate code for the part that is not".

The generated interceptor is a table, a bounds check and a fallback:

```csharp
namespace Augur.Interceptors
{
    file static class Text_Pad
    {
        private static readonly string[] _domain_0 = new string[] { "", "0", "00" };

        [InterceptsLocation(1, "...")]
        public static string Pad_CompileTime0(int n)
        {
            if (n < 0 || n > 2)
            {
                return global::Text.Pad(n);
            }

            return _domain_0[n];
        }
    }
}
```

**What was measured before shipping.**

1. **Interception is per call site, not per argument.** The interceptor handles
   every call at that location, whatever the argument turns out to be, so a
   domain is only useful with a fallback for out-of-domain values. The fallback
   has to reach the original method without being intercepted again, and it does:
   Roslyn does not feed a generator's own output back into that generator, so a
   call inside an interceptor body is not itself a call site. `Pad(1000)` printed
   the real `Pad` output while `Pad(2)` came from the table.
2. **Recursion inside the target body works, with a caveat.** A self-recursive
   `Fib` with a domain of `0..10` answered `Fib(10)` from the table with no
   runtime calls. `Fib(12)` fell back and walked the recursion at runtime,
   re-entering the interceptor at every step. Correct, but the bounds check runs
   on every step, so the domain has to be chosen with the recursion in mind.
3. **A range is not a legal attribute argument.** `[CompileTime(domain: 0..1024)]`
   is not valid C#, so the API is two integer arguments, `min` then `max`, written
   positionally or named. `AUGUR011` rejects an empty, inverted or oversized
   domain, and a bound the compiler cannot resolve to a constant.
4. **Only integral domains are indexable.** The table is indexed by the argument,
   so the method must take exactly one integral parameter. A `string` argument
   cannot be a table index, and multi-parameter domains are a cartesian product:
   two parameters each spanning 1024 values is a million evaluations in the
   compiler. Both are refused rather than silently exploded.
5. **The signature has to be reproduced exactly.** `ref`, `out`, `in`, default
   values and `params` all have to appear in the interceptor signature or the
   compiler rejects the interception. Domains currently require a plain single
   parameter, so those cases are reported by `AUGUR011` instead of emitting
   broken code.

**Still open.**

1. **Enum and `char` domains.** Enums and chars are indexable and are the natural
   next step; strings are explicitly refused because a dictionary lookup is not
   cheaper than the original call.
2. **Per-parameter domains.** A method with two parameters could freeze the pair
   as a nested table when the product fits the budget. The budget has to be
   stated before the product is computed.
3. **Visibility.** There is no way for a user to see the table that was baked in.
   `EmitCompilerGeneratedFiles` shows it, but a diagnostic or a dump flag would
   make the feature legible.

## Non-goals

These are not deferred; they are outside what the platform allows.

- **Instance methods and extension methods.** An interceptor must declare a
  matching `this` parameter. A generated class cannot be the user's class, so
  there is no way to satisfy `CS9148`.
- **Constructors, property access and operators.** They are not invocations, so
  Roslyn never produces an interceptable location for them.
- **Local functions.** Interceptors must be ordinary member methods of a type.
- **Arbitrary code at build time.** Augur will not become a scripting engine.
  `[CompileTime]` methods are compiled and executed, but they are still C#, and
  they must be pure for the result to mean anything.

## Diagnostics to add

Diagnostics are added when they ship, so this list is a plan, not a claim.

| ID | Message | Why |
| --- | --- | --- |
| `AUGUR011` | The declared domain is empty, inverted, too wide or not indexable | Shipped. Guards the code generation in section 3 |
| `AUGUR012` | Target reads outside the compilation | Shipped. `DateTime.Now`, `Random`, file or network access are named at the attribute before the method is run |
| `AUGUR013` | Target is an instance or extension method | Split out of `AUGUR001`; the reason is `CS9148`, and it is unfixable |
| `AUGUR014` | Parameter kinds cannot be reproduced in the interceptor | `out`, `ref`, `in`, `params` mismatches |
| `AUGUR015` | A type in the target signature is not accessible from the interceptor | Shipped. The `CS0122` that used to surface inside the generated file is now reported at the attribute |
| `AUGUR016` | Generic call site has type arguments from an enclosing type parameter | `CS9144` |
| `AUGUR017` | Two interceptors target the same call site | Generator bug or user-written attribute |
| `AUGUR018` | `async` target | Interception works, synchronous execution in the compiler does not |
| `AUGUR019` | Debug dump of the frozen value and its call sites | A debug flag, for people who need to see what got baked in |
| `AUGUR020` | A multi-parameter domain is larger than the budget | The cartesian product of the parameter domains |

`AUGUR004` is already taken. It used to reject arrays; it now refuses a frozen
value that is too large to write into the generated file.

A namespace diagnostic is not on the list. Roslyn reports `CS9137` when an
interceptor lives in a namespace that the project has not opted in, and the
message already contains the exact line to add to the project. Augur has nothing
to add to that.

## How this was measured

The ceiling table came from a throwaway incremental generator that walks every
`InvocationExpressionSyntax` in the compilation, calls
`SemanticModel.GetInterceptableLocation(invocation)`, and emits
`location.GetInterceptsLocationAttributeSyntax()` on a candidate interceptor
whose body is supplied by the probe. Hand written attribute data does not work;
`CS9234` reports that no matching file was found in the compilation. The
attribute has to come from Roslyn.

The domain probes used the same generator with a table, a bounds check and a
fallback call in the interceptor body. The cost numbers came from timing
`dotnet build` on generated console projects with and without the analyzer
attached, three runs each, taking the best.

Build each case with `-p:UseSharedCompilation=false`. The shared compiler
process caches incremental generator output, so a probe run that reuses
`VBCSCompiler` can report zero attributes for a file that does have them.
