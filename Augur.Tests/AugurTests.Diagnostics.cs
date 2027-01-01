using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Augur.Tests;

public partial class AugurTests
{
    [Fact(DisplayName = "Generic method is rejected")]
    public void Case11()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Echo
                {
                    [CompileTime]
                    public static string Repeat<T>(T value)
                    {
                        return value.ToString();
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Echo.Repeat(1));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR002", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An instance method freezes and round-trips")]
    public async Task Case12()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial class Calculator
                {
                    [CompileTime]
                    public int Add(int a, int b)
                    {
                        return a + b;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var calculator = new Calculator();
                    System.Console.WriteLine(calculator.Add(1, 2));
                }
            }
            """;

        // The generated part, and the same source running for real: the instance
        // receiver is constructed by the execution wrapper and the call site is
        // intercepted back to the frozen sum.
        var run = RunGenerator(source);
        await Verify(run).WithoutInjectedAttribute();
        Assert.Equal("3", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "Oversized frozen value is rejected")]
    public void Case15()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Big
                {
                    [CompileTime]
                    public static int[] Values()
                    {
                        var values = new int[4000];
                        for (int i = 0; i < values.Length; i++)
                        {
                            values[i] = i;
                        }

                        return values;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Big.Values().Length);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR004", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Non constant argument is reported and runs at runtime")]
    public void Case16()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Primes
                {
                    [CompileTime]
                    public static int UpTo(int limit)
                    {
                        return limit;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    int value = 5;
                    System.Console.WriteLine(Primes.UpTo(value));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR005", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Throw during execution produces diagnostic")]
    public void Case17()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Boom
                {
                    [CompileTime]
                    public static int Go()
                    {
                        throw new System.Exception("boom");
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Boom.Go());
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR007", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Multidimensional array results are rejected before serialization")]
    public void Case56()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 2)]
                    public static int[,] Matrix(int n) => new int[n, n];
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Matrix(2)[0, 0]);
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR003", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AD0001", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Unsupported return type is rejected")]
    public void Case61()
    {
        var source = """
            using Augur;
            using Cases;
            using System;

            public struct Point
            {
                public int X;
                public object Id;
            }

            namespace Cases
            {
                public static partial class Geometry
                {
                    [CompileTime]
                    public static Point MakePoint()
                    {
                        return new Point { X = 1, Id = Guid.Empty };
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Geometry.MakePoint().X);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        var diagnostic = Assert.Single(
            diagnostics.Where(d => string.Equals(d.Id, "AUGUR003", StringComparison.Ordinal))
        );

        // The refusal names the offending member, not just the type.
        Assert.Contains("Id", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain(
            diagnostics,
            d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Private target is rejected with AUGUR015")]
    public void Case62()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    private static int Add(int a, int b) => a + b;

                    public static int Run()
                    {
                        return Add(2, 3);
                    }
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR015", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Add.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Target in a private nested type is rejected with AUGUR015")]
    public void Case63()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    private static partial class Inner
                    {
                        [CompileTime]
                        public static int Add(int a, int b) => a + b;
                    }

                    public static int Run()
                    {
                        return Inner.Add(2, 3);
                    }
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR015", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Add.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Target in a file scoped type is rejected with AUGUR015")]
    public void Case64()
    {
        var source = """
            using Augur;

            file static class Holder
            {
                [CompileTime]
                public static int Add(int a, int b) => a + b;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Holder.Add(2, 3));
                }
            }
            """;

        var result = RunGenerator(source);
        var diagnostic = result
            .Diagnostics.Where(candidate =>
                string.Equals(candidate.Id, "AUGUR015", StringComparison.Ordinal)
            )
            .Single();
        Assert.Contains(
            "file scoped",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Add.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Protected target is rejected with AUGUR015")]
    public void Case65()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    protected static int Add(int a, int b) => a + b;
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR015", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "The accessibility diagnostic points at the attribute")]
    public void Case66()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    private static int Add(int a, int b) => a + b;
                }
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.First(candidate =>
                string.Equals(candidate.Id, "AUGUR015", StringComparison.Ordinal)
            );
        var location = diagnostic.Location;
        var line = location.GetLineSpan().StartLinePosition.Line;
        var text = source.Split('\n')[line].Trim();
        Assert.Equal("[CompileTime]", text);
    }

    [Fact(DisplayName = "A private target fails a real build with AUGUR015")]
    public void Case67()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    private static int Add(int a, int b) => a + b;

                    public static int Run()
                    {
                        return Add(2, 3);
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Run());
                }
            }
            """;

        // The build has to stop at the attribute. Before AUGUR015 the same source
        // got as far as the wrapper compilation and failed as AUGUR006 with CS0122
        // quoted from a file nobody wrote.
        Action run = () => RunConsumer(source);
        var failure = Assert.Throws<InvalidOperationException>(run);
        Assert.Contains("AUGUR015", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AUGUR006", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Internal target is frozen")]
    public void Case68()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                internal static partial class Calculator
                {
                    [CompileTime(0, 9)]
                    internal static int SquarePlusOne(int value) => value * value + 1;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(3));
                    var runtime = 4;
                    System.Console.WriteLine(Calculator.SquarePlusOne(runtime));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("10\n17", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Private helper called by a target still freezes")]
    public void Case69()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Twice() => Helper() + Helper();

                    private static int Helper() => 21;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Twice());
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("42", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A local function target is rejected with AUGUR021")]
    public void Case71()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    public static void Main()
                    {
                        [CompileTime]
                        static int Twice(int x) => x * 2;
                        System.Console.WriteLine(Twice(21));
                    }
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR021", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Twice.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "The local function diagnostic points at the attribute")]
    public void Case72()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Program
                {
                    public static void Main()
                    {
                        [CompileTime]
                        static int Twice(int x) => x * 2;
                    }
                }
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.First(candidate =>
                string.Equals(candidate.Id, "AUGUR021", StringComparison.Ordinal)
            );
        var line = diagnostic.Location.GetLineSpan().StartLinePosition.Line;
        Assert.Equal("[CompileTime]", source.Split('\n')[line].Trim());
    }

    [Fact(DisplayName = "A target with no call site is reported with AUGUR022")]
    public void Case73()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Answer() => 42;
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR022", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Answer.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A target reached only through a generic type is reported with AUGUR022")]
    public void Case74()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Box<T>
                {
                    [CompileTime]
                    public static int Inside(int x) => x + 41;
                }
            }

            public static class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Box<int>.Inside(1));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR022", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Inside.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A foreign CompileTime attribute on a local function is not AUGUR021")]
    public void Case75()
    {
        var source = """
            using Augur;

            namespace Other
            {
                public class CompileTimeAttribute : Attribute
                {
                }
            }

            public static class Program
            {
                public static void Main()
                {
                    [Other.CompileTime]
                    static int Twice(int x) => x * 2;
                    System.Console.WriteLine(Twice(21));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR021", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An inline asset over the cap is refused")]
    public void Case81()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "augur-asset-" + Guid.NewGuid().ToString("N") + ".bin"
        );
        var bytes = new byte[800];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);

        var source = $$"""
            using System;
            using System.IO;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Assets
                {
                    [CompileTime]
                    public static byte[] Load() => File.ReadAllBytes("{{path}}");
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Assets.Load().Length);
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR004", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Assets.Load", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A private enum in the signature is rejected with AUGUR015")]
    public void Case84()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Selector
                {
                    private enum Mode
                    {
                        Off,
                        On,
                    }

                    [CompileTime]
                    public static Mode WhichMode(int n)
                    {
                        return n == 3 ? Mode.On : Mode.Off;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Selector.WhichMode(3));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR015", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Selector.WhichMode", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An async target that writes a file is refused before anything runs")]
    public void Case85()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "augur-async-" + Guid.NewGuid().ToString("N") + ".txt"
        );
        var source = $$"""
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calc
                {
                    [CompileTime]
                    public static async Task<int> Touch()
                    {
                        File.WriteAllText("{{path}}", "the build machine wrote this");
                        await Task.Yield();
                        return 1;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calc.Touch().Result);
                }
            }
            """;

        // The refusal lands at the attribute before the wrapper is compiled or
        // run, so the body never executes and the file never appears. The write
        // sits before the first await: under the pre-fix behaviour the wrapper
        // ran inside the compiler, so this is the regression proof.
        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR018", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Calc.Touch", StringComparison.Ordinal)
        );
        Assert.False(File.Exists(path));
    }

    [Fact(DisplayName = "An async target is reported with AUGUR018 at the attribute")]
    public void Case86()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calc
                {
                    [CompileTime]
                    public static async Task<int> Double(int n)
                    {
                        await Task.Yield();
                        return n * 2;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calc.Double(21).Result);
                }
            }
            """;

        var result = RunGenerator(source);
        var diagnostic = result.Diagnostics.First(candidate =>
            string.Equals(candidate.Id, "AUGUR018", StringComparison.Ordinal)
        );

        // The message says async is not supported; it is no longer a serialisation
        // failure about a state machine box.
        Assert.DoesNotContain(
            diagnostic.GetMessage(),
            "AsyncStateMachineBox",
            StringComparison.Ordinal
        );

        var line = diagnostic.Location.GetLineSpan().StartLinePosition.Line;
        Assert.Equal("[CompileTime]", source.Split('\n')[line].Trim());
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Calc.Double", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An async void target is reported with AUGUR018")]
    public void Case87()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calc
                {
                    [CompileTime]
                    public static async void Fire()
                    {
                        await Task.Yield();
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Calc.Fire();
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR018", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR006", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Calc.Fire", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An async target with a domain is still refused before anything runs")]
    public void Case88()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calc
                {
                    [CompileTime(0, 10)]
                    public static async Task<int> Double(int n)
                    {
                        await Task.Yield();
                        return n * 2;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calc.Double(21).Result);
                }
            }
            """;

        // The domain is valid, so the only refusal is AUGUR018, and the target
        // is still refused before any wrapper is compiled or run.
        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR018", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Calc.Double", StringComparison.Ordinal)
        );
    }

    [Fact(
        DisplayName = "A serialization failure is reported located with the method name and reason"
    )]
    public void Case101()
    {
        var source = """
            using Augur;
            using Cases;
            using System.Collections.Immutable;

            namespace Cases
            {
                public static partial class Frozen
                {
                    [CompileTime]
                    public static ImmutableArray<int> Default() => default;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Frozen.Default().IsDefault);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        var diagnostic = Assert.Single(
            diagnostics.Where(d => string.Equals(d.Id, "AUGUR008", StringComparison.Ordinal))
        );

        // The method name and the reason reach the build output, and the
        // diagnostic is squiggled on the attribute rather than reported at
        // Location.None.
        Assert.NotNull(diagnostic.Location.SourceTree);
        var message = diagnostic.GetMessage();
        Assert.Contains("Default", message, StringComparison.Ordinal);
        Assert.Contains("default ImmutableArray", message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A class no constructor can reproduce is refused with the member named")]
    public void Case109()
    {
        var source = """
            using Augur;
            using Cases;

            public class Tag
            {
                public readonly int Id;

                public Tag(string label)
                {
                }
            }

            namespace Cases
            {
                public static partial class Frozen
                {
                    [CompileTime]
                    public static Tag Get() => new Tag("x");
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Frozen.Get().Id);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        var diagnostic = Assert.Single(
            diagnostics.Where(d => string.Equals(d.Id, "AUGUR003", StringComparison.Ordinal))
        );

        // The refusal names the member no constructor covers, and the
        // diagnostic points at the attribute.
        Assert.NotNull(diagnostic.Location.SourceTree);
        var message = diagnostic.GetMessage();
        Assert.Contains("Get", message, StringComparison.Ordinal);
        Assert.Contains(
            "Member 'Id' of type 'int' is not covered by any constructor",
            message,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A receiver in the global namespace is refused")]
    public void Case114()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b) => a + b;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(1, 2));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR024", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.Contains("Calculator.Add", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A receiver that is not partial is refused")]
    public void Case115()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static class Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(1, 2));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR025", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An instance method with no parameterless constructor is refused")]
    public void Case116()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial class Calculator
                {
                    public Calculator(int seed)
                    {
                    }

                    [CompileTime]
                    public int Add(int a, int b) => a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(new Calculator(0).Add(1, 2));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR026", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A struct receiver freezes and round-trips")]
    public async Task Case117()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial struct Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(1, 2));
                }
            }
            """;

        var run = RunGenerator(source);
        await Verify(run).WithoutInjectedAttribute();
        Assert.Equal("3", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A record receiver freezes and round-trips")]
    public async Task Case118()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial record Recorder
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Recorder.Add(1, 2));
                }
            }
            """;

        var run = RunGenerator(source);
        await Verify(run).WithoutInjectedAttribute();
        Assert.Equal("3", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "An interface receiver freezes as a partial part")]
    public async Task Case119()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public partial interface ICalculator
                {
                    [CompileTime]
                    static int Add(int a, int b) => a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(ICalculator.Add(1, 2));
                }
            }
            """;

        var run = RunGenerator(source);
        await Verify(run).WithoutInjectedAttribute();
        Assert.Equal("3", RunConsumer(source).TrimEnd());
    }

    [Fact(DisplayName = "A value that does not round-trip is refused with AUGUR008")]
    public void Case125()
    {
        var source = """
            using Augur;
            using Cases;
            using System.Runtime.InteropServices;

            namespace Cases
            {
                public static partial class Signals
                {
                    [CompileTime]
                    public static NFloat Signal() => NFloat.PositiveInfinity;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Signals.Signal());
                }
            }
            """;

        // NFloat's Parse reads the current culture's infinity symbol: pin the
        // culture (Case39 explains) so the probe refuses on any machine - CI
        // runs the invariant culture, where "Infinity" would parse.
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            var diagnostics = RunGenerator(source).Diagnostics;
            var diagnostic = Assert.Single(
                diagnostics.Where(d => string.Equals(d.Id, "AUGUR008", StringComparison.Ordinal))
            );

            // The method name and the round-trip reason reach the build output.
            var message = diagnostic.GetMessage();
            Assert.Contains("Signal", message, StringComparison.Ordinal);
            Assert.Contains("does not round-trip through Parse", message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact(DisplayName = "An ambiguous shape is refused with its candidates named")]
    public void Case127()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                // Parse rebuilds the value plus one while TryParse rebuilds
                // it exactly: the shape candidates disagree about the frozen
                // value, and Augur refuses instead of silently picking one.
                public struct Split
                {
                    public int Value;

                    public override string ToString() => Value.ToString();

                    public static Split Parse(string text) =>
                        new Split { Value = int.Parse(text) + 1 };

                    public static bool TryParse(string text, out Split result)
                    {
                        result = new Split { Value = int.Parse(text) };
                        return true;
                    }
                }

                public static partial class Picks
                {
                    [CompileTime]
                    public static Split Pick() => new Split { Value = 42 };
                }

                public class Program
                {
                    public static void Main()
                    {
                        Console.WriteLine(Picks.Pick());
                    }
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source)
                .Diagnostics.Where(d => string.Equals(d.Id, "AUGUR008", StringComparison.Ordinal))
        );

        // The disagreement and both candidates reach the build output.
        var message = diagnostic.GetMessage();
        Assert.Contains("Pick", message, StringComparison.Ordinal);
        Assert.Contains("is ambiguous", message, StringComparison.Ordinal);
        Assert.Contains("Parse(string)", message, StringComparison.Ordinal);
        Assert.Contains("TryParse(string, out T)", message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A failing shape is refused with its candidates named")]
    public void Case128()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                // The only shape candidate refuses the value's own text, so
                // the literal is refused with the candidate named rather than
                // silently mis-rendered.
                public struct Refuse
                {
                    public int Value;

                    public override string ToString() => Value.ToString();

                    public static bool TryParse(string text, out Refuse result)
                    {
                        result = new Refuse { Value = int.Parse(text) };
                        return false;
                    }
                }

                public static partial class Gates
                {
                    [CompileTime]
                    public static Refuse Gate() => new Refuse { Value = 42 };
                }

                public class Program
                {
                    public static void Main()
                    {
                        Console.WriteLine(Gates.Gate());
                    }
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source)
                .Diagnostics.Where(d => string.Equals(d.Id, "AUGUR008", StringComparison.Ordinal))
        );

        var message = diagnostic.GetMessage();
        Assert.Contains("Gate", message, StringComparison.Ordinal);
        Assert.Contains("Refuse", message, StringComparison.Ordinal);
        Assert.Contains(
            "does not round-trip through TryParse(string, out T)",
            message,
            StringComparison.Ordinal
        );
    }
}
