using Microsoft.CodeAnalysis;

namespace Augur.Tests;

public partial class AugurTests
{
    [Fact(DisplayName = "Unroll unrolls a loop over a frozen collection")]
    public async Task Case129()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    public static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    )
                    {
                        var body = template.Body.ToString();
                        var statements =
                            new global::System.Collections.Generic.List<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.StatementSyntax
                            >();
                        foreach (var value in values)
                        {
                            statements.Add(
                                global::Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseStatement(
                                    (body.Replace("value", value.ToString()) + ";")
                                )
                            );
                        }

                        return global::Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Block(statements);
                    }

                    public static void Run()
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value);
                        System.Console.WriteLine(total);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        await Verify(RunGenerator(source)).WithoutInjectedAttribute();
        Assert.Equal("6", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "Unroll builds a comptime lookup table from expressions")]
    public async Task Case130()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static char[] Letters() => ['a', 'b', 'C'];

                    static char[] Unroll<T, N>(
                        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
                        Func<T, N> syntax
                    ) => default!;

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static char[] MakeTable()
                    {
                        char[] table = Unroll(Letters(), c => char.ToUpperInvariant(c));
                        return table;
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() =>
                    System.Console.WriteLine(string.Join(",", Program.MakeTable()));
            }
            """;

        await Verify(RunGenerator(source)).WithoutInjectedAttribute();
        Assert.Equal("A,B,C", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "Freezing survives inside a rewritten body")]
    public async Task Case131()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int Offset() => 10;

                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        var offset = Offset();
                        var total = 0;
                        Unroll(Seeds(), value => total += value * offset);
                        System.Console.WriteLine(total);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        await Verify(RunGenerator(source)).WithoutInjectedAttribute();
        Assert.Equal("60", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A rewritten body intercepts generic containing methods")]
    public async Task Case132()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run<T>(T seed)
                        where T : struct
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value + seed.ToString().Length);
                        System.Console.WriteLine(total);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run(3);
            }
            """;

        Assert.Equal("9", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A rewritten body intercepts async containing methods")]
    public async Task Case133()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static async System.Threading.Tasks.Task RunAsync()
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value);
                        await System.Threading.Tasks.Task.Delay(0);
                        System.Console.WriteLine(total);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() =>
                    Program.RunAsync().GetAwaiter().GetResult();
            }
            """;

        Assert.Equal("6", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A rewrite link that does not resolve is reported")]
    public void Case134()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(Ghost))] T[] values,
                        Action<T> syntax
                    ) { }

                    public static void Run()
                    {
                        Unroll([1], value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR027");
    }

    [Fact(DisplayName = "A non-static stub does not link")]
    public void Case135()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial class Program
                {
                    void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    void UnrollLoop() { }

                    public void Run()
                    {
                        Unroll([1], value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR027");
    }

    [Fact(DisplayName = "A domain argument that is not frozen is reported")]
    public void Case136()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        var seeds = new int[] { 1 };
                        Unroll(seeds, value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR028");
    }

    [Fact(DisplayName = "A template argument that is not a lambda is reported")]
    public void Case137()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(Seeds(), AddValue);
                    }

                    static void AddValue(int value) { }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR029");
    }

    [Fact(DisplayName = "A statement rewrite outside a statement position is reported")]
    public void Case138()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        var unused = Unroll(Seeds(), value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR030");
    }

    [Fact(DisplayName = "A rewrite stub with no call site is reported")]
    public void Case139()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR032");
    }

    [Fact(DisplayName = "Several rewrites in one method all land in the carrier")]
    public async Task Case140()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    [CompileTime]
                    public static int[] Odds() => [1, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value);
                        Unroll(Odds(), value => total += value * 10);
                        System.Console.WriteLine(total);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        Assert.Equal("46", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "Statement and expression rewrites share one carrier")]
    public async Task Case141()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    [CompileTime]
                    public static char[] Letters() => ['a', 'b'];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    static char[] UnrollChars<T, N>(
                        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
                        Func<T, N> syntax
                    ) => default!;

                    

                    public static void Run()
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value);
                        char[] table = UnrollChars(Letters(), c => char.ToUpperInvariant(c));
                        System.Console.WriteLine(total + string.Join("", table));
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        Assert.Equal("3AB", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A statement rewrite in an expression-bodied method is reported")]
    public void Case142()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run() => Unroll(Seeds(), value => { });
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR030");
    }

    [Fact(DisplayName = "A domain the compiler could not evaluate is reported")]
    public void Case143()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    static void Broken()
                    {
                        var text = "not a number";
                        text = 5;
                    }

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR031");
    }

    [Fact(DisplayName = "Two expression rewrites in one statement both land")]
    public async Task Case144()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static char[] Letters() => ['a', 'b'];

                    [CompileTime]
                    public static char[] Digits() => ['0', '1'];

                    static char[] UnrollChars<T, N>(
                        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
                        Func<T, N> syntax
                    ) => default!;

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    static string Join(char[] first, char[] second) =>
                        string.Join("/", first) + "/" + string.Join("/", second);

                    public static void Run()
                    {
                        string combined = Join(
                            UnrollChars(Letters(), c => char.ToUpperInvariant(c)),
                            UnrollChars(Digits(), d => char.ToLowerInvariant(d))
                        );
                        System.Console.WriteLine(combined);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        Assert.Equal("A/B/0/1", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A rewrite nested inside another rewrite's template is reported")]
    public void Case145()
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    [CompileTime]
                    public static char[] Digits() => ['0'];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    static char[] UnrollChars<T, N>(
                        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
                        Func<T, N> syntax
                    ) => default!;

                    

                    public static List<string> results = new();

                    public static void Run()
                    {
                        Unroll(
                            Seeds(),
                            value =>
                                results.Add(
                                    string.Join("", UnrollChars(Digits(), d => (char)(d + value)))
                                )
                        );
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR030");
    }

    [Fact(DisplayName = "A delegate reference to the rewritten method is reported")]
    public void Case146()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        var total = 0;
                        Unroll(Seeds(), value => total += value);
                        System.Console.WriteLine(total);
                    }

                    public static void Use()
                    {
                        Action action = Run;
                        action();
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR033");
    }

    [Fact(DisplayName = "An attribute on a later parameter breaks the link")]
    public void Case147()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        T[] values,
                        [CompileTimeRewrite(nameof(UnrollLoop))] Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR027");
    }

    [Fact(DisplayName = "A reference warning does not block a later method's rewrite")]
    public async Task Case148()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void First()
                    {
                        Unroll(Seeds(), value => total += value);
                        Action action = First;
                    }

                    public static void Second()
                    {
                        Unroll(Seeds(), value => total += value);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.First();
                    Program.Second();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("AUGUR033", output);
        var lastLine = output.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).Last();
        Assert.Equal("12", lastLine.Trim());
    }

    [Fact(DisplayName = "A block template keeps each copy's own scope")]
    public async Task Case149()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { var doubled = value * 2; total += doubled; });
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.Run();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        Assert.Equal("12", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A block template that returns is reported")]
    public void Case150()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(
                            Seeds(),
                            value => { if (value == 2) return; total += value; }
                        );
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR029");
    }

    [Fact(DisplayName = "A block-bodied value-returning template is reported")]
    public void Case151()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static char[] UnrollChars<T, N>(
                        [CompileTimeRewrite(nameof(UpperLoop))] T[] values,
                        Func<T, N> syntax
                    ) => default!;

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static char[] Run()
                    {
                        char[] tables = UnrollChars(Seeds(), value => { return new[] { (char)value }; });
                        return tables;
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR029");
    }

    [Fact(DisplayName = "A negative frozen value keeps its parentheses")]
    public async Task Case152()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Negatives() => [-3, -1];

                    public static int total = 0;

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(Negatives(), value => total += value.CompareTo(-10));
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.Run();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        Assert.Equal("2", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A generic delegate capture of the rewritten method is reported")]
    public void Case153()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static T Scale<T>(T value)
                    {
                        Unroll(Seeds(), inner => { });
                        return value;
                    }

                    public static void Use()
                    {
                        Func<int, int> action = Scale<int>;
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Use();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR033");
    }

    [Fact(DisplayName = "A method-group argument is not exempted as a call target")]
    public void Case154()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public delegate void Callback(Callback next);

                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run(Callback next)
                    {
                        Unroll(Seeds(), value => { });
                    }

                    public static void Use()
                    {
                        Run(Run);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Use();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR033");
    }

    [Fact(DisplayName = "The ready-made Unroll needs no declaration")]
    public async Task Case155()
    {
        var source = """
            using System;
            using Augur;
            using Cases;
            using static Augur.Unrolls;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    public static void Run()
                    {
                        Unroll(Seeds(), value => total += value);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.Run();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        await Verify(RunGenerator(source)).WithoutInjectedAttribute();
        Assert.Equal("6", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "The ready-made Unroll rewrites through a qualified call")]
    public async Task Case156()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    public static void Run()
                    {
                        Unrolls.Unroll(Seeds(), value => total += value);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.Run();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        Assert.Equal("6", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A user-declared stub coexists with the ready-made one")]
    public async Task Case157()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2, 3];

                    public static int total = 0;

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UserLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static void Run()
                    {
                        Unroll(Seeds(), value => total += value);
                        Unrolls.Unroll(Seeds(), value => total += value * 10);
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    Program.Run();
                    System.Console.WriteLine(Program.total);
                }
            }
            """;

        Assert.Equal("66", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "The ready-made UnrollTable builds a lookup table")]
    public async Task Case158()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Codes() => [65, 66, 67];

                    public static void Run()
                    {
                        char[] letters = Unrolls.UnrollTable(Codes(), code => (char)code);
                        System.Console.WriteLine(string.Join("", letters));
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        Assert.Equal("ABC", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "The ready-made Unroll rewrites across project references")]
    public void Case159()
    {
        var libASource = """
            using Augur;

            namespace LibA;

            public static partial class Helper
            {
                [CompileTime]
                public static int[] Seeds() => [1, 2, 3];

                public static int[] Get() => Seeds();
            }
            """;

        var libBSource = """
            using Augur;
            using static Augur.Unrolls;

            namespace LibB;

            public static partial class Worker
            {
                public static int Work()
                {
                    var total = 0;
                    Unroll(LibA.Helper.Seeds(), value => total += value);
                    return total;
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    System.Console.WriteLine(Worker.Work());
                }
            }
            """;

        Assert.Equal("6", RunReferencingConsumer(libASource, libBSource, friend: false).TrimEnd());
    }

    [Fact(DisplayName = "A friend assembly sees the compiled copy and acknowledges the shadowing")]
    public void Case160()
    {
        var libASource = """
            using Augur;
            using System.Runtime.CompilerServices;

            [assembly: InternalsVisibleTo("libB")]

            namespace LibA;

            public static partial class Helper
            {
                [CompileTime]
                public static int[] Seeds() => [1, 2, 3];

                public static int[] Get() => Seeds();
            }
            """;

        var libBSource = """
            using Augur;
            using static Augur.Unrolls;

            namespace LibB;

            public static partial class Worker
            {
                public static int Work()
                {
                    var total = 0;
                    Unroll(LibA.Helper.Seeds(), value => total += value);
                    return total;
                }
            }

            public class EntryPoint
            {
                public static void Main()
                {
                    System.Console.WriteLine(Worker.Work());
                }
            }
            """;

        Assert.Equal("6", RunReferencingConsumer(libASource, libBSource, friend: true).TrimEnd());
    }

    // The generated wrapper calls the rewriter with the template and the frozen
    // values, so a signature that cannot answer that call fails the wrapper's
    // own compile - reported rather than swallowed.
    [Fact(DisplayName = "A rewriter the wrapper cannot call is reported")]
    public void Case161()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static void UnrollLoop(int count) { }

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR031");
    }

    // The wrapper is a type of its own, so a private rewriter sits out of its
    // reach: the broken link is reported instead of surfacing inside the wrapper.
    [Fact(DisplayName = "A private rewriter does not link")]
    public void Case162()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    private static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Augur.Unrolls.UnrollLoop(template, values);

                    public static void Run()
                    {
                        Unroll([1], value => { });
                    }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR027");
    }

    // A file can carry the injected name without being the injection, and then
    // its uncalled stub belongs to the consumer: the diagnostic stands.
    [Fact(DisplayName = "A user stub in a file carrying the injected name is reported")]
    public void Case163()
    {
        var source = $$"""
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UpperLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UserLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);
                }
            }
            """;

        AssertRewriteDiagnostic(RunGenerator(source, "Unrolls.g.cs"), "AUGUR032");
    }

    // The substitution swaps only real references to the template's parameter:
    // a member access, an argument label and a shadowing declaration keep their
    // own meaning, or the emitted copies would not compile.
    [Fact(DisplayName = "A member access in the template keeps its own name")]
    public void Case164()
    {
        var source = """
            using System;
            using System.Linq;
            using Augur;
            using Cases;
            using static Augur.Unrolls;

            namespace Cases
            {
                public sealed class Box
                {
                    public int value;
                }

                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    public static Box box = new Box { value = 3 };
                    public static int total;

                    public static void Run()
                    {
                        Unroll(Seeds(), value => total += value + box.value);
                    }
                }
            }
            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }

            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        Assert.Contains("total += 1 + box.value", CarrierText(result), StringComparison.Ordinal);
    }

    // A named argument's label is a name, so only its argument is swapped - and
    // the template's parameter may be written parenthesised.
    [Fact(DisplayName = "A named argument keeps its label")]
    public void Case165()
    {
        var source = """
            using System;
            using System.Linq;
            using Augur;
            using Cases;
            using static Augur.Unrolls;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    public static int total;

                    public static int Add(int value) => value;

                    public static void Run()
                    {
                        Unroll(Seeds(), (value) => total += Add(value: value));
                    }
                }
            }
            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }

            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        Assert.Contains("total += Add(value: 1);", GeneratedText(result), StringComparison.Ordinal);
    }

    // A nested lambda that reuses the parameter's name shadows it, so the
    // references inside belong to the inner lambda, not the template.
    [Fact(DisplayName = "A nested lambda shadows the template's parameter")]
    public void Case166()
    {
        var source = """
            using System;
            using System.Linq;
            using Augur;
            using Cases;
            using static Augur.Unrolls;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    public static int[] numbers = [1, 2, 3];
                    public static int total;

                    public static void Run()
                    {
                        Unroll(Seeds(), value => total += numbers.Sum(value => value));
                    }
                }
            }
            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }

            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        Assert.Contains(
            "total += numbers.Sum(value => value);",
            GeneratedText(result),
            StringComparison.Ordinal
        );
    }

    // The rewriter is the consumer's code, so an unsupported template is a
    // refusal to name rather than a generator fault that stops the run.
    [Fact(DisplayName = "A rewriter that throws is reported")]
    public void Case167()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax UnrollLoop(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => throw new NotSupportedException("no such template");

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { });
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR031");
    }

    // The rewriter's return type is the shape, so a statement rewrite handed an
    // expression is refused rather than spliced.
    [Fact(DisplayName = "A statement rewrite's rewriter must return a block")]
    public void Case168()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        UnrollLoop(
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                            global::System.Collections.Immutable.ImmutableArray<
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                            > values
                        ) => Loops.Table(template, values);

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { });
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR029");
    }

    // A block template carries every statement into each copy, so the copies
    // repeat the whole body rather than one of its statements.
    [Fact(DisplayName = "A block template repeats every statement per copy")]
    public void Case169()
    {
        var source = """
            using System;
            using Augur;
            using Cases;
            using static Augur.Unrolls;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    public static int total;

                    public static void Run()
                    {
                        Unroll(
                            Seeds(),
                            value =>
                            {
                                total += value;
                                total += 2;
                            }
                        );
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        var copies = CarrierText(result).Split(["total += 2;"], StringSplitOptions.None).Length - 1;
        Assert.True(copies >= 2, $"expected a copy per seed, found {copies}");
    }

    // A rewriter living inside a private nested type has to stay reachable, so
    // the invocation wrapper nests in that type's own declaration chain.
    [Fact(DisplayName = "A rewriter in a nested type is reached")]
    public void Case170()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    internal static partial class Inner
                    {
                        internal static void Unroll<T>(
                            [CompileTimeRewrite(nameof(UnrollLoop))] T[] values,
                            Action<T> syntax
                        ) { }

                        internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax
                            UnrollLoop(
                                global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                                global::System.Collections.Immutable.ImmutableArray<
                                    global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                                > values
                            ) => Loops.Statement(template, values);
                    }

                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    public static int total;

                    public static void Run()
                    {
                        Inner.Unroll(Seeds(), value => { total += value; });
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        Assert.Contains("total += 1;", CarrierText(result), StringComparison.Ordinal);
    }

    // A rewriter may carry a reserved keyword as its name, so the stub spells
    // it escaped and the emitted invocation escapes it too.
    [Fact(DisplayName = "A reserved-keyword rewriter rewrites like any other")]
    public void Case171()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    [CompileTime]
                    public static int[] Seeds() => [1, 2];

                    static void Unroll<T>(
                        [CompileTimeRewrite(nameof(@event))] T[] values,
                        Action<T> syntax
                    ) { }

                    internal static global::Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax @event(
                        global::Microsoft.CodeAnalysis.CSharp.Syntax.LambdaExpressionSyntax template,
                        global::System.Collections.Immutable.ImmutableArray<
                            global::Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax
                        > values
                    ) => Loops.Statement(template, values);

                    public static int total;

                    public static void Run()
                    {
                        Unroll(Seeds(), value => { total += value; });
                    }
                }
            }

            public class EntryPoint
            {
                public static void Main() => Program.Run();
            }
            """;

        var result = RunGenerator(source);
        AssertNoRewriteErrors(result);
        Assert.Contains("total += 1;", CarrierText(result), StringComparison.Ordinal);
    }

    private static void AssertNoRewriteErrors(GeneratorDriverRunResult result) =>
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
        );

    // The carrier a rewrite produced, which is what a substitution assertion is
    // about - the injected files and the attribute sources are noise here.
    private static string CarrierText(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .Results.SelectMany(run => run.GeneratedSources)
                .Where(source => source.HintName.Contains("_Rewrite", StringComparison.Ordinal))
                .Select(source => source.SourceText.ToString())
        );

    private static string GeneratedText(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .Results.SelectMany(run => run.GeneratedSources)
                .Select(source => source.SourceText.ToString())
        );

    private static void AssertRewriteDiagnostic(string source, string id)
    {
        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, id, StringComparison.Ordinal)
        );
    }

    private static void AssertRewriteDiagnostic(GeneratorDriverRunResult result, string id)
    {
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, id, StringComparison.Ordinal)
        );
    }
}
