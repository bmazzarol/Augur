# Compile-time rewriting

Augur freezes values: a `[CompileTime]` method runs once in the compiler and
every call site gets the result. Rewriting is the other direction - Augur
rewrites *syntax* at compile time: a method that takes specification syntax
plus frozen values and produces emitted syntax. `Unroll` is the proving
example - it unrolls a loop over a frozen collection, replacing the `Unroll`
call site with the unrolled body.

The capability is general:

```text
(specification syntax, frozen values) -> emitted syntax
```

- **Syntax in** - the stub's call site: the lambda template plus the domain
  reference.
- **Frozen values** - the domain, frozen by the existing `[CompileTime]`
  execute-and-serialize path.
- **Syntax out** - the unrolled body, emitted into the partial receiver.

The kernel is keyed off the attribute, never the stub's name: any stub whose
first parameter carries `[CompileTimeRewrite]` unfolds. `Unroll` is one use of
it, not a special case inside Augur.

## The proving example: `Unroll`

The stub is the marker. Its first parameter is the frozen domain, attributed
with the rewrite; the remaining parameter is the template. The attribute names
the **rewriter**: a static method on the stub's containing type that takes the
template as syntax together with the frozen values, and returns the syntax to
emit.

```csharp
using System;
using System.Collections.Immutable;
using Augur;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cases;

public static partial class Program
{
    [CompileTime]
    public static int[] Seeds() => [1, 2, 3];

    static void Unroll<T>(
        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
        Action<T> syntax
    ) { }

    // Template syntax and frozen values in, emitted syntax out. The body is the
    // substitution: one copy of the template per frozen value.
    internal static BlockSyntax UnrollLoop(
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> values
    ) => Substitute(template, values);

    public static void Run()
    {
        var total = 0;
        Unroll(Seeds(), value => total += value);
        Console.WriteLine(total); // prints 6; Run's body is unrolled
    }
}
```

The domain argument is a `[CompileTime]` method call or a `static readonly`
field; the template argument is a lambda. At the call site the containing
method is re-emitted with the call replaced - the receiver is `partial`, and
the generator supplies the unrolled body as a part of it:

```csharp
// generated - a part of Program, intercepted at Run's call sites
partial class Program
{
    [InterceptsLocation(...)]
    public static void Run_Rewrite0()
    {
        var total = 0;
        total += 1;
        total += 2;
        total += 3;
        Console.WriteLine(total);
    }
}
```

The template can reference the method's locals - `total` above - because the
re-emitted body *is* the method. Calls to other `[CompileTime]` methods inside
the rewritten body keep freezing, so a rewritten body composes with the
existing freeze path.

## The rewriter

The attribute names a method rather than a convention, so the rewriter is the
extension point. It receives the template as syntax - the lambda written at the
call site - and the frozen values as expression nodes, and returns the syntax
to splice in. Augur compiles the consumer's rewriter and invokes it through the
same wrapper machinery the freeze path uses; the syntax crosses into the loaded
wrapper and back out.

The return type is the shape: an `Action<T>` stub's rewriter returns a
`BlockSyntax`, a `Func<T, N>` stub's returns an `ExpressionSyntax`.

One rewriter per stub. The attribute names it, so a different body means a
different stub and rewriter pair - there is no per-call-site lambda selecting
between bodies.

A consumer-written rewriter is written against Roslyn, so such a consumer must
have Roslyn on its path. It will not compile until it does:

```xml
<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0" />
```

The built-in pair needs no such reference: `Unrolls`' stubs name rewriters that
live in the generator - `UnrollLoop` builds the statement block,
`UnrollTableLoop` the collection expression - so a consumer using only the
ready-made unrolls installs Augur and nothing else. A consumer writes its own
rewriter when its substitution differs from that pair's.

## The ready-made `Unroll`

The proving example declares its own stub - the kernel is keyed off the
attribute, never the stub's name, so any stub works. For the common case Augur
injects ready-made stubs instead, and the example needs no declaration:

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
        Console.WriteLine(total); // prints 6; Run's body is unrolled
    }
}
```

`Augur.Unrolls` ships both shapes under distinct names - `Unroll` for
statements and `UnrollTable` for a comptime lookup table. The table is the
call site's value, so assign the call:

```csharp
char[] letters = Unrolls.UnrollTable(Codes(), code => (char)code);
```

The shapes are not overloads of one name: an expression-bodied lambda prefers
`Func<T, N>`, so a statement-shaped call would bind to the table shape and
splice a collection into statement position. Distinct names keep every
declared-stub example's call shape working as written - and a declared stub
still works alongside: a member of the receiver shadows the imported type, so
`Program.Unroll` and `Unrolls.Unroll` never collide.

The first collision to know: a consumer declaring its own `Augur.Unrolls` - in
any file of that namespace - duplicates the injected class. The namespace
belongs to the injection; name a custom stub holder anything else.

A project reference brings the second. A consumer that references another
Augur-enabled library which grants it `InternalsVisibleTo` sees the referenced
library's compiled internal `Unrolls` beside its own injected copy: both
answer to `Augur.Unrolls`, so the compiler reports `CS0436` and keeps the
injected one. A build that treats warnings as errors fails on it - suppress
the warning with `<NoWarn>$(NoWarn);CS0436</NoWarn>`, or narrow the grant to
what the consumer truly needs. Without the grant the copies never meet and
the build stays clean.

## Which calls reach the rewritten body

The carrier is a separate method, not a replacement for `Run`: only direct
calls written in the current compilation's source are intercepted. These cases
run the original method - and therefore the stub body - instead:

- `Action action = Program.Run; action();` - a delegate captures the method,
  not the call site (`AUGUR033` reports the reference). A lambda that invokes
  the method, `() => Program.Run()`, is a direct call and still reaches the
  rewritten body.
- Calls from another assembly.
- Calls made from inside a generated body, including recursion and one
  rewritten method calling another: their locations are not in the original
  source, so they get no interceptor.

So "every refusal is a diagnostic, never silence" holds for the rules below -
a reference that cannot be intercepted is reported - but the cases above fall
through to the original method quietly, by design.

## Two template shapes

The delegate type tells the generator which syntax node the template carries,
so substitution stays type-correct:

| Template      | Syntax node           | Unrolled output |
| ------------- | --------------------- | --------------- |
| `Action<T>`   | `BlockSyntax`         | N statements    |
| `Func<T, N>`  | `ExpressionSyntax`    | N expressions   |

A void stub with `Action<T>` unfolds into statements: the call's statement is
replaced by one statement per frozen value. A value-returning stub with
`Func<T, N>` unfolds into expressions: the call site's expression is replaced
by a collection expression - and the natural output for N expressions is a
**comptime lookup table**, a collection whose elements are the lambda applied
to each frozen value. This is Zig's comptime array, the expression-shaped
counterpart to `inline for`.

```csharp
namespace Cases;

public static partial class Program
{
    [CompileTime]
    public static char[] Letters() => ['a', 'b', 'C'];

    static char[] Unroll<T, N>(
        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
        Func<T, N> syntax
    ) => default!;

    internal static ExpressionSyntax UpperLoop(
        LambdaExpressionSyntax template,
        ImmutableArray<ExpressionSyntax> values
    ) => Collect(template, values);

    public static char[] MakeTable()
    {
        char[] table = Unroll(Letters(), c => char.ToUpperInvariant(c));
        return table;
    }
}
```

```csharp
// generated
partial class Program
{
    [InterceptsLocation(...)]
    public static char[] MakeTable_Rewrite0()
    {
        char[] table =
        [
            char.ToUpperInvariant('a'),
            char.ToUpperInvariant('b'),
            char.ToUpperInvariant('C')
        ];
        return table;
    }
}
```

Same kernel, same *syntax in + frozen values -> syntax out* - only the
assembly differs: the N expressions land in a collection expression instead of
a statement block.

## The rules

**Stub.** Static. It takes exactly two parameters: the frozen domain,
attributed `[CompileTimeRewrite(nameof(Trigger))]` as the first, and the
template - a lambda - as the last. A middle parameter has nothing to forward.
Body: a stub - it never runs. Return type: `void` for a statement call site
(`Action<T>`), non-void for an expression call site (`Func<T, N>`); the delegate
shape and the return type are paired.

**Trigger.** Private. Static. Empty body. Found by name through the stub's
first-parameter attribute; it carries no attribute of its own.

**Receiver.** Partial, in a namespace the consumer opted into for interceptors.
The generator supplies the unrolled body as a part of it.

**Call site.** First argument: a frozen method call or a frozen field. Rest:
the lambda template. A statement rewrite must be a direct child of the method
body: `if (condition) { Unroll(...); }` is a whole statement in the `if` block,
not in the body, and is refused by `AUGUR030`.

**Domain.** The stub's first parameter must be a collection, and the frozen
value must be iterable: a zero-argument `[CompileTime]` method call, or a
`static readonly` field.

**Refusals.** Every refusal is a diagnostic, never silence:

- `AUGUR027` - the link is broken: the stub is not static, the attribute is
  not on the first parameter, the stub declares a middle parameter, or the
  named rewriter does not resolve to a static method on the stub's containing
  type.
- `AUGUR028` - the domain is not iterable: the first parameter is not a
  collection, the domain argument is not a frozen call or field, or the frozen
  value cannot be iterated or serialized.
- `AUGUR029` - no template: the stub's template parameter is not `Action<T>`
  or `Func<T, N>`, the return type does not pair with the shape, or the call
  site does not pass a lambda.
- `AUGUR030` - the containing method cannot carry the rewrite: a statement
  rewrite must be the whole statement of a block-bodied method, a direct child
  of its body, and a rewrite nested inside another rewrite's template is
  refused.
- `AUGUR031` - the domain could not be evaluated in the compiler.
- `AUGUR032` - the stub is never called, so nothing is rewritten from it.
- `AUGUR033` - a reference to the rewritten method cannot be intercepted: a
  method group or delegate runs the original method and its stub body.

## Limits

A rewrite is compile-time only: one wrapper evaluation per distinct domain per
containing method, one generated file per rewritten method, zero runtime cost -
the loop is gone from the emitted IL. Generic and async containing methods are
supported; the rewritten member intercepts them like any other interceptor.

An expression-shape rewrite replaces the call with a collection expression, so
the call site needs a target type: `char[] table = Unroll(...)` works, and
`var table = Unroll(...)` does not (CS9176 - the compiler cannot type a
collection expression without one).
