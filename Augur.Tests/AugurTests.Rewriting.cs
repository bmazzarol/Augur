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

                    static void UnrollLoop() { }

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
        var source = """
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

                    static void UpperLoop() { }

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
        var source = """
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

                    static void UnrollLoop() { }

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

                    static void UnrollLoop() { }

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

        var output = RunConsumer(source);
        Console.Error.WriteLine("CASE132 OUT >>>" + output + "<<<");
        Assert.Equal("9", output.TrimEnd());
    }

    [Fact(DisplayName = "A rewritten body intercepts async containing methods")]
    public async Task Case133()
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

                    static void UnrollLoop() { }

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

                    static void UnrollLoop() { }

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
        var source = """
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

                    static void UnrollLoop() { }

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
        var source = """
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

                    static void UnrollLoop() { }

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

                    static void UnrollLoop() { }
                }
            }
            """;

        AssertRewriteDiagnostic(source, "AUGUR032");
    }

    private static void AssertRewriteDiagnostic(string source, string id)
    {
        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, id, StringComparison.Ordinal)
        );
    }
}