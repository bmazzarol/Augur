# Roadmap

Augur's ceiling is set by C# 12 interceptors, not by Augur. Everything below
was measured against a real compiler, not guessed. Each row is a probe that
either produced a frozen value or produced a Roslyn error.

## The measured ceiling

A call is interceptable when `SemanticModel.GetInterceptableLocation(invocation)`
returns a location and the generated interceptor's signature matches the target
exactly. Roslyn then rewrites that one call site.

| Target | Interceptable | Evidence |
|---|---|---|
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

## What that makes possible

Three things are worth pursuing, in this order.

### 1. Widen the value surface (Tier 1)

The current serializer stops at primitives, `string`, `char`, nullables and
collections of those. The ceiling is much wider: any value that can be written
as a C# expression can be frozen. Arrays are the obvious example. Today
`AUGUR004` rejects them because a frozen array is one shared mutable static.
Emitting the literal **at each call site** instead removes the sharing problem
entirely, and the probe shows it compiles and runs.

Enums, tuples, structs, `decimal`, `DateTime`, `TimeSpan` and
`IReadOnlyList<T>` are all expressible as expressions. The blocker is
accessibility, not capability: a private nested type in the target signature
cannot be referenced from the generated interceptor, so the generator has to
detect that and report it rather than emit broken code.

### 2. Make compile-time execution cheap (Tier 1)

Every frozen target currently compiles a whole in-memory compilation with
Firebreak, emits a PE, loads it and calls the wrapper. That is the dominant
cost of Augur, and it is repeated per target method.

Two wins are available:

- **Constant folding in the compiler.** For a method whose body is a single
  expression over literals, evaluate it with a small evaluator over the
  semantic model instead of spinning a PE. No compile, no load, no process.
  This handles the lookup-table case, which is the case people actually use.
- **One PE per target, not per group.** Group every call site of a method,
  emit one wrapper with one call per distinct argument set, execute once, and
  reuse the assembly across the group. Cache the result by canonical argument
  key so a rebuild that changes nothing does nothing.

### 3. Generate code, not just values (Tier 2)

This is the direction that makes Augur interesting rather than a constant
folder. Interceptors replace a call with an expression, and the expression can
be computed at compile time by generated code. A `[CompileTime]` method that is
called with **runtime arguments** cannot be folded, but it can be
*specialised*: evaluate the function over a bounded domain at build time, emit
the table, and emit an indexed lookup at the call site.

```csharp
[CompileTime(domain: 0..1024)]
static string Pad(int n) => new string('0', n);

Console.WriteLine(Pad(lineLength));   // lineLength is runtime data
```

The call site becomes `AugurTable_3[lineLength]`. The function is evaluated a
thousand times in the compiler and never at runtime. That is the closest C# can
get to Zig's `comptime`: not "run anything during compilation", but "run the
part that is known, and generate code for the part that is not".

## Diagnostics to add

Diagnostics are added when they ship, so this list is a plan, not a claim.

| ID | Message | Why |
|---|---|---|
| `AUGUR011` | `Augur.Interceptors` is not in `InterceptorsNamespaces` | The silent fallback is Augur's most reported confusion |
| `AUGUR012` | Target is an instance or extension method | Split out of `AUGUR001`; the reason is `CS9148`, and it is unfixable |
| `AUGUR013` | Parameter kinds cannot be reproduced in the interceptor | `out`, `ref`, `in`, `params` mismatches |
| `AUGUR014` | A type in the target signature is not accessible from the interceptor | `CS0122` / `CS0051` |
| `AUGUR015` | Target reads outside the compilation | `DateTime.Now`, `Random`, file or network access |
| `AUGUR016` | Frozen value exceeds the emitted size guard | A one megabyte literal in a generated file helps nobody |
| `AUGUR017` | Generic call site has type arguments from an enclosing type parameter | `CS9144` |
| `AUGUR018` | Two interceptors target the same call site | Generator bug or user-written attribute |
| `AUGUR019` | `async` target | Interception works, synchronous execution in the compiler does not |
| `AUGUR020` | Debug dump of the frozen value and its call sites | `AugurDebug` flag, for people who need to see what got baked in |

## Non-goals

These are not deferred; they are outside what the platform allows.

- **Instance methods and extension methods.** An interceptor must declare a
  matching `this` parameter. A generated class cannot be the user's class, so
  there is no way to satisfy `CS9148`.
- **Constructors, property access and operators.** They are not invocations,
  so Roslyn never produces an interceptable location for them.
- **Local functions.** Interceptors must be ordinary member methods of a type.
- **Arbitrary code at build time.** Augur will not become a scripting engine.
  `[CompileTime]` methods are compiled and executed, but they are still C#,
  and they must be pure for the result to mean anything.

## How this was measured

The table above came from a throwaway incremental generator that walks every
`InvocationExpressionSyntax` in the compilation, calls
`SemanticModel.GetInterceptableLocation(invocation)`, and emits
`location.GetInterceptsLocationAttributeSyntax()` on a candidate interceptor
whose body is supplied by the probe. Hand written attribute data does not work;
`CS9234` reports that no matching file was found in the compilation. The
attribute has to come from Roslyn.

Build each case with `-p:UseSharedCompilation=false`. The shared compiler
process caches incremental generator output, so a probe run that reuses
`VBCSCompiler` can report zero attributes for a file that does have them.

## Order of work

1. `AUGUR011`, the namespace warning. Small, and it removes a class of support
   requests.
2. Argument canonicalisation and the compile-once cache. Fixes the compile
   cost before anything else gets more expensive.
3. Array and enum returns, with per-call-site literals.
4. The expression evaluator fast path for bodies that are a single literal
   expression.
5. Struct, tuple, `decimal`, `DateTime`, `TimeSpan` returns, with `AUGUR014`
   guarding accessibility.
6. Generics for concrete call sites, `AUGUR017` for the rest.
7. Domain-bounded specialisation, the code generation work in section 3.

Tier 1 ships before Tier 2. Tier 2 changes what Augur is, and it should not
ship until the boring parts are fast and boring.
