using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Augur;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using VerifyTests;
using VerifyXunit;
using Xunit;

namespace Augur.Tests;

public static class ModuleInit
{
    [ModuleInitializer]
    public static void Init()
    {
        VerifySourceGenerators.Initialize();
    }
}

public class AugurTests
{
    private static MetadataReference[] FrameworkReferences()
    {
        return AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToArray();
    }

    private static CSharpCompilation CreateCompilation(string source)
    {
        return CSharpCompilation.Create(
            "Consumer",
            new[]
            {
                CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)),
            },
            FrameworkReferences()
        );
    }

    private static GeneratorDriverRunResult RunGenerator(string source)
    {
        return CSharpGeneratorDriver
            .Create(new AugurSourceGenerator())
            .RunGenerators(CreateCompilation(source))
            .GetRunResult();
    }

    // The files a run actually produced. A target Augur refuses must not appear
    // here, otherwise the diagnostic is followed by source nobody asked for.
    private static string[] HintNames(GeneratorDriverRunResult result)
    {
        return result
            .Results.SelectMany(generatorResult => generatorResult.GeneratedSources)
            .Select(source => source.HintName)
            .ToArray();
    }

    [Fact(DisplayName = "Simple int returns")]
    public Task Case1()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b)
                {
                    return a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(2, 3));
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Simple int returns intercepted value")]
    public void Case2()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b)
                {
                    return a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(2, 3));
                    System.Console.WriteLine(Calculator.Add(2, 3));
                    System.Console.WriteLine(Calculator.Add(4, 5));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("5\n5\n9", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Top level statements are intercepted")]
    public void Case3()
    {
        var source = """
            using Augur;

            System.Console.WriteLine(Calculator.Add(2, 3));
            System.Console.WriteLine(Calculator.Pad(3));
            System.Console.WriteLine(Calculator.Pad(1000).Length);

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b) => a + b;

                [CompileTime(0, 255)]
                public static string Pad(int n) => new string('0', n);
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("5\n000\n1000", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Original method is not called at runtime")]
    public void Case4()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                public static bool OriginalMethodRan;

                [CompileTime]
                public static int Add(int a, int b)
                {
                    OriginalMethodRan = true;
                    return a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(2, 3));
                    System.Console.WriteLine(Calculator.OriginalMethodRan);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("5", output, StringComparison.Ordinal);
        Assert.DoesNotContain("True", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "List result is generated")]
    public void Case5()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Primes
            {
                [CompileTime]
                public static List<int> UpTo(int limit)
                {
                    var result = new List<int>();
                    for (int candidate = 2; candidate <= limit; candidate++)
                    {
                        bool prime = true;
                        for (int divisor = 2; divisor * divisor <= candidate; divisor++)
                        {
                            if (candidate % divisor == 0)
                            {
                                prime = false;
                                break;
                            }
                        }

                        if (prime)
                        {
                            result.Add(candidate);
                        }
                    }

                    return result;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    foreach (var prime in Primes.UpTo(20))
                    {
                        Console.Write(prime + " ");
                    }
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("2 3 5 7 11 13 17 19", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "List result uses generated cache")]
    public void Case6()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Primes
            {
                public static bool MethodRan;

                [CompileTime]
                public static List<int> UpTo(int limit)
                {
                    MethodRan = true;
                    return new List<int> { 2, 3, 5, 7, 11, 13, 17, 19 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Primes.UpTo(20).Count);
                    Console.WriteLine(Primes.MethodRan);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("8", output, StringComparison.Ordinal);
        Assert.DoesNotContain("True", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Dictionary result is generated")]
    public void Case7()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Lookup
            {
                [CompileTime]
                public static Dictionary<string, int> Build()
                {
                    return new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Lookup.Build()["b"]);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("2", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "String result is generated")]
    public void Case8()
    {
        var source = """
            using Augur;

            public static class Messages
            {
                [CompileTime]
                public static string Greeting(string name)
                {
                    return "hello " + name;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Messages.Greeting("world"));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("hello world", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Nested augur calls are inlined")]
    public void Case9()
    {
        var source = """
            using Augur;

            public static class Primes
            {
                [CompileTime]
                public static int Answer()
                {
                    return 42;
                }

                [CompileTime]
                public static int Doubled()
                {
                    return Answer() * 2;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Primes.Doubled());
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("84", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Nullable result is generated")]
    public void Case10()
    {
        var source = """
            using Augur;

            public static class Lookup
            {
                [CompileTime]
                public static string? Name(int id)
                {
                    return id == 1 ? "augur" : null;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Lookup.Name(1) ?? "missing");
                    System.Console.WriteLine(Lookup.Name(2) ?? "missing");
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("augur", output, StringComparison.Ordinal);
        Assert.Contains("missing", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Generic method is rejected")]
    public void Case11()
    {
        var source = """
            using Augur;

            public static class Echo
            {
                [CompileTime]
                public static string Repeat<T>(T value)
                {
                    return value.ToString();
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

    [Fact(DisplayName = "Non static method is rejected")]
    public void Case12()
    {
        var source = """
            using Augur;

            public class Calculator
            {
                [CompileTime]
                public int Add(int a, int b)
                {
                    return a + b;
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

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR001", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Array result is frozen")]
    public void Case13()
    {
        var source = """
            using Augur;
            using System;

            public static class Squares
            {
                [CompileTime]
                public static int[] UpTo(int count)
                {
                    var values = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        values[i] = i * i;
                    }

                    return values;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(string.Join(",", Squares.UpTo(3)));
                    Console.WriteLine(string.Join(",", Squares.UpTo(4)));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("0,1,4", output, StringComparison.Ordinal);
        Assert.Contains("0,1,4,9", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Frozen values are not shared between call sites")]
    public void Case14()
    {
        var source = """
            using Augur;
            using System;

            public static class Squares
            {
                [CompileTime]
                public static int[] UpTo(int count)
                {
                    return new int[] { 1, 2, 3 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var first = Squares.UpTo(3);
                    first[0] = 99;
                    Console.WriteLine(string.Join(",", first));
                    Console.WriteLine(string.Join(",", Squares.UpTo(3)));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("99,2,3", output, StringComparison.Ordinal);
        Assert.Contains("\n1,2,3", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Oversized frozen value is rejected")]
    public void Case15()
    {
        var source = """
            using Augur;

            public static class Big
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

    [Fact(DisplayName = "Non constant argument is rejected")]
    public void Case16()
    {
        var source = """
            using Augur;

            public static class Primes
            {
                [CompileTime]
                public static int UpTo(int limit)
                {
                    return limit;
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

            public static class Boom
            {
                [CompileTime]
                public static int Go()
                {
                    throw new System.Exception("boom");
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

    [Fact(DisplayName = "Overloads generate separate files")]
    public Task Case18()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b)
                {
                    return a + b;
                }

                [CompileTime]
                public static string Add(string a, string b)
                {
                    return a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(2, 3));
                    System.Console.WriteLine(Calculator.Add("a", "b"));
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Overloads are both intercepted")]
    public void Case19()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b)
                {
                    return a + b;
                }

                [CompileTime]
                public static string Add(string a, string b)
                {
                    return a + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Add(2, 3));
                    System.Console.WriteLine(Calculator.Add("a", "b"));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("5\nab", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Domain table answers runtime arguments")]
    public void Case20()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 10)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    int runtimeValue = 3;
                    System.Console.WriteLine(Calculator.SquarePlusOne(runtimeValue));
                    System.Console.WriteLine(Calculator.SquarePlusOne(7));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("10\n50", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Domain generates a table and a bounds check")]
    public Task Case21()
    {
        var source = """
            using System;
            using Augur;

            public class Calculator
            {
                [CompileTime(0, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "A mutable domain writes switch arms so callers do not share the table")]
    public Task Case22()
    {
        var source = """
            using System;
            using Augur;

            public static class Rule
            {
                [CompileTime('a', 'c')]
                public static char[] Match(char letter)
                {
                    return new char[] { letter };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Rule.Match('b')[0]);
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Argument outside the domain falls back to the real method")]
    public void Case23()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    int outsideDomain = 9;
                    System.Console.WriteLine(Calculator.SquarePlusOne(outsideDomain));
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("82\n5", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Domain with two parameters is rejected")]
    public void Case24()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 10)]
                public static int SquareWithOffset(int n, int offset) => n * n + offset;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquareWithOffset(2, 1));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Oversized domain is rejected")]
    public void Case25()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 5000)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Self recursive target with a domain is frozen")]
    public void Case26()
    {
        var source = """
            using Augur;

            public static class Fib
            {
                [CompileTime(0, 10)]
                public static int Value(int n)
                {
                    if (n < 2)
                    {
                        return n;
                    }

                    return Value(n - 1) + Value(n - 2);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    int runtimeValue = 6;
                    System.Console.WriteLine(Fib.Value(runtimeValue));
                    System.Console.WriteLine(Fib.Value(10));
                    System.Console.WriteLine(Fib.Value(12));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("8\n55\n144", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Inverted domain is rejected")]
    public void Case27()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(10, 0)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Negative domain is indexed from the lower bound")]
    public void Case28()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(-2, 2)]
                public static int SignedSquare(int n) => n * n;
            }

            public class Program
            {
                public static void Main()
                {
                    int runtimeValue = -2;
                    System.Console.WriteLine(Calculator.SignedSquare(runtimeValue));
                    System.Console.WriteLine(Calculator.SignedSquare(0));
                    System.Console.WriteLine(Calculator.SignedSquare(3));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("4\n0\n9", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A domain on a narrow parameter type still intercepts")]
    public void Case29()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 255)]
                public static int Square(byte n) => n * n;
            }

            public class Program
            {
                public static void Main()
                {
                    byte runtimeValue = 12;
                    System.Console.WriteLine(Calculator.Square(runtimeValue));
                    System.Console.WriteLine(Calculator.Square(3));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("144\n9", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A char parameter domain is indexed by its code point")]
    public void Case30()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime('a', 'c')]
                public static char Upper(char n) => char.ToUpper(n);
            }

            public class Program
            {
                public static void Main()
                {
                    char runtimeValue = 'b';
                    System.Console.WriteLine(Calculator.Upper(runtimeValue));
                    System.Console.WriteLine(Calculator.Upper('z'));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("B\nZ", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Domain with mutable results builds a fresh value per call")]
    public void Case31()
    {
        var source = """
            using System;
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 2)]
                public static int[] Squares(int n)
                {
                    var result = new int[n + 1];
                    for (var i = 0; i <= n; i++)
                    {
                        result[i] = i * i;
                    }

                    return result;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var first = Calculator.Squares(2);
                    first[0] = 99;
                    var second = Calculator.Squares(2);
                    System.Console.WriteLine(first[0] + " " + second[0]);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("99 0", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A domain emits one table and one bounds check")]
    public void Case32()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(1));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out _,
            TestContext.Current.CancellationToken
        );

        var generated = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));

        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 1, 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 0 || n > 3)", generated, StringComparison.Ordinal);
        Assert.Contains(
            "return global::Calculator.SquarePlusOne(n);",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Enum member bounds have to be cast to integer")]
    public void Case33()
    {
        var source = """
            using Augur;

            public enum Size
            {
                Small = 1,
                Large = 3,
            }

            public static class Calculator
            {
                [CompileTime((int)Size.Small, (int)Size.Large)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Narrow integral domain bounds are read as constants")]
    public void Case34()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                const ushort End = 3;

                [CompileTime(0, End)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 1, 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Signed byte domain bounds are read as constants")]
    public void Case35()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                const sbyte Start = -2;
                const sbyte End = 2;

                [CompileTime(Start, End)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(0));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 5, 2, 1, 2, 5 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < -2 || n > 2)", generated, StringComparison.Ordinal);
        Assert.Contains("_domain_0[(int)(n + 2)]", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Property assignment bounds bind to their properties")]
    public void Case36()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(Max = 3, Min = 1)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 1 || n > 3)", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Positional bounds fill the parameters named bounds leave empty")]
    public void Case37()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(min: 1, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 1 || n > 3)", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "An unrelated attribute spelled CompileTime does not steal the domain")]
    public void Case38()
    {
        var source = """
            using Augur;

            namespace Other
            {
                public class CompileTimeAttribute : System.Attribute { }
            }

            public static class Calculator
            {
                [Other.CompileTime]
                [CompileTime(1, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Domain with only one bound is rejected")]
    public void Case39()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(Min = 1)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A domain that covers the whole parameter type still falls back safely")]
    public void Case40()
    {
        var source = """
            using Augur;

            public static class Digits
            {
                [CompileTime(byte.MinValue, byte.MaxValue)]
                public static int Squared(byte b) => b * b;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Digits.Squared(0));
                    System.Console.WriteLine(Digits.Squared(255));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("0", output, StringComparison.Ordinal);
        Assert.Contains("65025", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "The widest allowed domain is frozen")]
    public void Case41()
    {
        var source = """
            using Augur;

            public static class Table
            {
                [CompileTime(0, 4095)]
                public static int PlusOne(int n) => n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Table.PlusOne(4095));
                    System.Console.WriteLine(Table.PlusOne(4096));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("4096", output, StringComparison.Ordinal);
        Assert.Contains("4097", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A domain on a reference parameter is rejected")]
    public void Case42()
    {
        var source = """
            using Augur;

            public static class Text
            {
                [CompileTime(0, 3)]
                public static int LengthOf(string value) => value.Length;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Text.LengthOf("abc"));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A domain on a ref parameter is rejected")]
    public void Case43()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 3)]
                public static int DoubledInPlace(ref int n) => n * 2;
            }

            public class Program
            {
                public static void Main()
                {
                    int value = 2;
                    System.Console.WriteLine(Calculator.DoubledInPlace(ref value));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A domain on a parameter with a default value is rejected")]
    public void Case44()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 3)]
                public static int PlusOne(int n = 1) => n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.PlusOne(2));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    // A domain that covers every value of its argument type is the one case
    // where the switch in the generated interceptor has no reachable fallback
    // arm. That is legal C#, but it is easy to emit a dead arm the compiler
    // rejects.
    [Fact(DisplayName = "A domain that covers every value of the argument still compiles")]
    public void Case45()
    {
        var source = """
            using Augur;

            public static class Table
            {
                public static bool MethodRan;

                [CompileTime(0, 255)]
                public static byte[] Bytes(byte value)
                {
                    MethodRan = true;
                    return new byte[] { value };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Table.Bytes(7).Length);
                    Console.WriteLine(Table.Bytes(byte.MaxValue).Length);
                    Console.WriteLine(Table.MethodRan);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Equal("1\n1\nFalse", output.Trim());
    }

    // A char domain cannot be matched by integer switch arms, so the generated
    // interceptor widens the argument before switching.
    [Fact(DisplayName = "A char domain writes switch arms the argument type accepts")]
    public void Case46()
    {
        var source = """
            using Augur;

            public static class Rule
            {
                [CompileTime('a', 'c')]
                public static char[] Match(char letter)
                {
                    return new char[] { letter };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Rule.Match('b')[0]);
                    Console.WriteLine(Rule.Match('z')[0]);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("b", output, StringComparison.Ordinal);
        Assert.Contains("z", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A domain at the bottom of int is rendered without overflow")]
    public void Case47()
    {
        var source = """
            using Augur;

            public static class Edge
            {
                public static bool MethodRan;

                [CompileTime(int.MinValue, int.MinValue + 2)]
                public static int Describe(int value)
                {
                    MethodRan = true;
                    return value == int.MinValue ? -1 : 1;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Edge.Describe(int.MinValue));
                    Console.WriteLine(Edge.Describe(int.MinValue + 2));
                    Console.WriteLine(Edge.MethodRan);
                    Console.WriteLine(Edge.Describe(0));
                    Console.WriteLine(Edge.MethodRan);
                }
            }
            """;

        var output = RunConsumer(source);
        // The two in-domain answers come from the table, so the real method never
        // runs. The third argument is outside the domain, so it does.
        Assert.Equal("-1\n1\nFalse\n1\nTrue", output.Trim());
    }

    // C# attribute arguments can mix constructor positional arguments with
    // property assignments, so [CompileTime(0, 3, Max = 2)] narrows to 0..2
    // rather than being rejected as a duplicate bound.
    [Fact(DisplayName = "Property bounds override the constructor bounds")]
    public void Case48()
    {
        var source = """
            using Augur;
            using System;

            public class Clamped
            {
                [CompileTime(0, 3, Max = 2)]
                public static int Twice(int value)
                {
                    return value * 2;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Clamped.Twice(2));
                    Console.WriteLine(Clamped.Twice(3));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        // The constructor sets 0..3 and the property narrows it to 0..2.
        Assert.Contains("value < 0 || value > 2", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Named constructor bounds are read in order")]
    public void Case49()
    {
        var source = """
            using Augur;

            public class Clamped
            {
                [CompileTime(min: 1, max: 4)]
                public static int Twice(int value)
                {
                    return value * 2;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Clamped.Twice(3));
                }
            }
            """;

        var generated = GeneratedDomain(source);
        Assert.Contains("value < 1 || value > 4", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A frozen dictionary keeps its entries but not its comparer")]
    public void Case50()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Lookup
            {
                [CompileTime]
                public static Dictionary<string, int> CaseInsensitive()
                {
                    return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "on", 1 }
                    };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var table = Lookup.CaseInsensitive();
                    System.Console.WriteLine(table.ContainsKey("on") ? "on kept" : "on lost");
                    System.Console.WriteLine(table.ContainsKey("ON") ? "ON kept" : "ON lost");
                }
            }
            """;

        var output = RunConsumer(source);
        // The frozen literal is rebuilt with the default comparer: the entries
        // survive, the case-insensitive comparison does not.
        Assert.Contains("on kept", output, StringComparison.Ordinal);
        Assert.Contains("ON lost", output, StringComparison.Ordinal);
    }

    private static string GeneratedDomain(string source)
    {
        CSharpGeneratorDriver
            .Create(new AugurSourceGenerator())
            .RunGeneratorsAndUpdateCompilation(
                CreateCompilation(source),
                out var generatedCompilation,
                out _,
                TestContext.Current.CancellationToken
            );

        return generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Domain bounds the parameter type cannot hold are rejected")]
    public void Case51()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(-1, 1)]
                public static int[] Window(byte n) => new int[] { n };
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Window(1)[0]);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR011", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Domain bounds at the limit of the parameter type are accepted")]
    public void Case52()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 255)]
                public static int Square(byte n) => n * n;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Square(2));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out _,
            TestContext.Current.CancellationToken
        );

        var generated = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));

        Assert.Contains("if (n < 0 || n > 255)", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Constant domain bounds are read from the constant")]
    public void Case53()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                const int Upper = 3;

                [CompileTime(0, Upper)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out _,
            TestContext.Current.CancellationToken
        );

        var generated = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));

        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 1, 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 0 || n > 3)", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Named domain bounds bind to their constructor parameters")]
    public void Case54()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(max: 3, min: 1)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out _,
            TestContext.Current.CancellationToken
        );

        var generated = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));

        Assert.Contains(
            "private static readonly int[] _domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 1 || n > 3)", generated, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A qualified attribute still carries its domain")]
    public void Case55()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [global::Augur.CompileTime(0, 3)]
                public static int SquarePlusOne(int n) => n * n + 1;
            }

            public class Program
            {
                public static void Main()
                {
                    int runtimeValue = 2;
                    System.Console.WriteLine(Calculator.SquarePlusOne(runtimeValue));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out _,
            TestContext.Current.CancellationToken
        );

        var generated = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .First(text => text.Contains("_domain_0", StringComparison.Ordinal));

        Assert.Contains("if (n < 0 || n > 3)", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR005", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Multidimensional array results are rejected before serialization")]
    public void Case56()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime(0, 2)]
                public static int[,] Matrix(int n) => new int[n, n];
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

    [Fact(DisplayName = "Targets that normalize to the same file name get distinct files")]
    public void Case57()
    {
        var source = """
            using Augur;

            namespace A.B
            {
                public static class C
                {
                    [CompileTime(0, 2)]
                    public static int Value(int n) => n;
                }
            }

            namespace A_B
            {
                public static class C
                {
                    [CompileTime(0, 2)]
                    public static int Value(int n) => n + 1;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(A.B.C.Value(1));
                    System.Console.WriteLine(A_B.C.Value(1));
                }
            }
            """;

        var driver = CSharpGeneratorDriver.Create(new AugurSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out var diagnostics,
            TestContext.Current.CancellationToken
        );

        var interceptors = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .Where(text => text.Contains("InterceptsLocationAttribute", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(2, interceptors.Count);
        Assert.DoesNotContain(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "FB0002", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Self recursive target is rejected")]
    public void Case58()
    {
        var source = """
            using Augur;

            public static class Fib
            {
                [CompileTime]
                public static int Value(int n)
                {
                    if (n < 2)
                    {
                        return n;
                    }

                    return Value(n - 1) + Value(n - 2);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Fib.Value(10));
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR005", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "CompileTime calls inside a target body are frozen")]
    public void Case59()
    {
        var source = """
            using Augur;
            using System;

            public static class Parts
            {
                [CompileTime]
                public static int Base()
                {
                    return 7;
                }

                [CompileTime]
                public static int Twice()
                {
                    return Base() + Base();
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Parts.Twice());
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("14", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Same named nested types do not collide")]
    public void Case60()
    {
        var source = """
            using Augur;

            public static class OuterA
            {
                public static class Calc
                {
                    [CompileTime]
                    public static int Add(int value)
                    {
                        return value + 1;
                    }
                }
            }

            public static class OuterB
            {
                public static class Calc
                {
                    [CompileTime]
                    public static int Add(int value)
                    {
                        return value + 2;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(OuterA.Calc.Add(1));
                    System.Console.WriteLine(OuterB.Calc.Add(1));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("2\n3", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Unsupported return type is rejected")]
    public void Case61()
    {
        var source = """
            using Augur;

            public struct Point
            {
                public int X;
                public int Y;
            }

            public static class Geometry
            {
                [CompileTime]
                public static Point MakePoint()
                {
                    return new Point { X = 1, Y = 2 };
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
        Assert.Contains(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR003", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "Private target is rejected with AUGUR015")]
    public void Case62()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                private static int Add(int a, int b) => a + b;

                public static int Run()
                {
                    return Add(2, 3);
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

            public static class Calculator
            {
                private static class Inner
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;
                }

                public static int Run()
                {
                    return Inner.Add(2, 3);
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

            public static class Calculator
            {
                [CompileTime]
                protected static int Add(int a, int b) => a + b;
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

            public static class Calculator
            {
                [CompileTime]
                private static int Add(int a, int b) => a + b;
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

            public static class Calculator
            {
                [CompileTime]
                private static int Add(int a, int b) => a + b;

                public static int Run()
                {
                    return Add(2, 3);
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

            internal static class Calculator
            {
                [CompileTime(0, 9)]
                internal static int SquarePlusOne(int value) => value * value + 1;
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

            public static class Calculator
            {
                [CompileTime]
                public static int Twice() => Helper() + Helper();

                private static int Helper() => 21;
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

    [Fact(DisplayName = "A nameof is not a side effect")]
    public void Case70()
    {
        var source = """
using Augur;

public static class Calc
{
    [CompileTime]
    public static string Label() => nameof(System.DateTime.Now);
}
""";

        var diagnostics = RunGenerator(source)
            .Results.SelectMany(r => r.Diagnostics)
            .Select(d => d.ToString())
            .ToArray();
        Assert.DoesNotContain("AUGUR012", string.Join("\n", diagnostics), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A statically imported clock read is rejected with AUGUR012")]
    public void Case71()
    {
        var source = """
using Augur;
using static System.DateTime;

public static class Calc
{
    [CompileTime]
    public static int Year() => Now.Year;
}
""";

        Assert.Contains(
            "AUGUR012",
            string.Join(
                "\n",
                RunGenerator(source)
                    .Results.SelectMany(r => r.Diagnostics)
                    .Select(d => d.ToString())
            ),
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "An implicit new is rejected with AUGUR012")]
    public void Case72()
    {
        var source = """
using Augur;
using System.IO;

public static class Calc
{
    [CompileTime]
    public static int Count()
    {
        StreamWriter writer = new("side-effect.txt");
        return 1;
    }
}
""";

        Assert.Contains(
            "AUGUR012",
            string.Join(
                "\n",
                RunGenerator(source)
                    .Results.SelectMany(r => r.Diagnostics)
                    .Select(d => d.ToString())
            ),
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A statically imported file call is rejected with AUGUR012")]
    public void Case73()
    {
        var source = """
using Augur;
using static System.IO.File;

public static class Calc
{
    [CompileTime]
    public static int Count() => ReadAllText("asset.bin").Length;
}
""";

        Assert.Contains(
            "AUGUR012",
            string.Join(
                "\n",
                RunGenerator(source)
                    .Results.SelectMany(r => r.Diagnostics)
                    .Select(d => d.ToString())
            ),
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A rejected target does not run through an accepted one")]
    public void Case74()
    {
        var marker = Path.Combine(
            Path.GetTempPath(),
            "augur012-reached-" + Guid.NewGuid().ToString("N")
        );
        var source = """
using Augur;

public static class Calc
{
    [CompileTime]
    public static int A() => B();

    [CompileTime]
    public static int B()
    {
        System.IO.File.WriteAllText("MARKER", "written by a target Augur refused");
        return 1;
    }
}

public class Program
{
    static void Main() => System.Console.WriteLine(Calc.A());
}
""".Replace("MARKER", marker);

        var exception = Assert.Throws<InvalidOperationException>(() => RunConsumer(source));
        Assert.Contains("AUGUR012", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "Augur must not run a body it refused");
    }

    /// <summary>
    /// Builds a real console application with the Augur generator attached and
    /// the interceptor namespaces enabled, then runs it. Interceptors only
    /// apply in namespaces the compiler has opted in to, so the programmatic
    /// driver used for the other tests cannot prove that interception fires.
    /// </summary>
    private static string RunConsumer(string source)
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "augur-e2e-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDirectory);

        File.WriteAllText(Path.Combine(tempDirectory, "Program.cs"), source);
        var firebreakReference = File.Exists(AugurE2EPaths.FirebreakProject)
            ? "<ProjectReference Include=\""
                + AugurE2EPaths.FirebreakProject
                + "\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />"
            : "<PackageReference Include=\"Firebreak\" Version=\""
                + AugurE2EPaths.FirebreakVersion
                + "\" PrivateAssets=\"all\" IncludeAssets=\"runtime\" />";

        File.WriteAllText(
            Path.Combine(tempDirectory, "consumer.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">"
                + Environment.NewLine
                + "  <PropertyGroup>"
                + Environment.NewLine
                + "    <OutputType>Exe</OutputType>"
                + Environment.NewLine
                + "    <TargetFramework>net10.0</TargetFramework>"
                + Environment.NewLine
                + "    <ImplicitUsings>enable</ImplicitUsings>"
                + Environment.NewLine
                + "    <InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>"
                + Environment.NewLine
                + "  </PropertyGroup>"
                + Environment.NewLine
                + "  <ItemGroup>"
                + Environment.NewLine
                + "    <ProjectReference Include=\""
                + AugurE2EPaths.AugurProject
                + "\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />"
                + Environment.NewLine
                + "    "
                + firebreakReference
                + Environment.NewLine
                + "  </ItemGroup>"
                + Environment.NewLine
                + "</Project>"
        );

        var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = "run --project " + tempDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            }
        );

        if (process is null)
        {
            throw new InvalidOperationException("Could not start dotnet.");
        }

        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "The Augur consumer project failed to run (exit "
                    + process.ExitCode
                    + "): "
                    + error
                    + " | "
                    + output
            );
        }

        return output;
    }

    // A frozen number is written back as a literal, so it round trips only if the
    // serialiser prints enough digits to rebuild the same bits. Each line compares
    // the literal the interceptor returns with the value the compiler would have
    // computed at run time.
    [Fact(DisplayName = "Frozen numbers round trip bit for bit")]
    public void Case75()
    {
        var source = """
            using Augur;

            public static class Numbers
            {
                [CompileTime]
                public static double Same(double value) => value;

                [CompileTime]
                public static float Same(float value) => value;

                [CompileTime]
                public static decimal Same(decimal value) => value;

                [CompileTime]
                public static char Same(char value) => value;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Numbers.Same(0.30000000000000004) == 0.30000000000000004);
                    System.Console.WriteLine(Numbers.Same(1.4e-323) == 1.4e-323);
                    System.Console.WriteLine(Numbers.Same(double.MinValue) == double.MinValue);
                    System.Console.WriteLine(Numbers.Same(double.MaxValue) == double.MaxValue);
                    System.Console.WriteLine(Numbers.Same(0.1f) == 0.1f);
                    System.Console.WriteLine(Numbers.Same(1.4012944e-45f) == 1.4012944e-45f);
                    System.Console.WriteLine(Numbers.Same(1.2345678901234567890123456789m) == 1.2345678901234567890123456789m);
                    System.Console.WriteLine(Numbers.Same('\u20ac') == '\u20ac');
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains(
            "True\nTrue\nTrue\nTrue\nTrue\nTrue\nTrue\nTrue",
            output,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A target that reads the clock is rejected with AUGUR012")]
    public void Case76()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => System.DateTime.Now.Year;

                public static int Run()
                {
                    return Year();
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Year.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A target that writes a file is rejected with AUGUR012")]
    public void Case77()
    {
        var source = """
            using Augur;
            using System.IO;

            public static class Calculator
            {
                [CompileTime]
                public static int BuildNumber()
                {
                    File.WriteAllText("build.txt", "1");
                    return 1;
                }
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.Where(candidate =>
                string.Equals(candidate.Id, "AUGUR012", StringComparison.Ordinal)
            )
            .Single();
        Assert.Contains(
            "System.IO.File",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A target that uses random is rejected with AUGUR012")]
    public void Case78()
    {
        var source = """
            using Augur;
            using System;

            public static class Calculator
            {
                [CompileTime]
                public static int Roll()
                {
                    return new Random().Next(1, 6);
                }
            }
            """;

        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A target that reads the environment is rejected with AUGUR012")]
    public void Case79()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static string Machine()
                {
                    return System.Environment.GetEnvironmentVariable("HOME");
                }
            }
            """;

        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A target that prints to the console is rejected with AUGUR012")]
    public void Case80()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Noisy()
                {
                    System.Console.WriteLine("building");
                    return 7;
                }
            }
            """;

        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "The side effect diagnostic names the offending call")]
    public void Case81()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => System.DateTime.Now.Year;
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.Where(candidate =>
                string.Equals(candidate.Id, "AUGUR012", StringComparison.Ordinal)
            )
            .Single();
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Year", message, StringComparison.Ordinal);
        Assert.Contains("System.DateTime.Now", message, StringComparison.Ordinal);
        Assert.DoesNotContain("global::", message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "The side effect diagnostic points at the attribute")]
    public void Case82()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => System.DateTime.Now.Year;
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.First(candidate =>
                string.Equals(candidate.Id, "AUGUR012", StringComparison.Ordinal)
            );
        var line = diagnostic.Location.GetLineSpan().StartLinePosition.Line;
        Assert.Equal("[CompileTime]", source.Split('\n')[line].Trim());
    }

    [Fact(DisplayName = "A date written as a literal is not a side effect")]
    public void Case83()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int YearOfTheContract() => new System.DateTime(2024, 1, 1).Year;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.YearOfTheContract());
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
        Assert.Contains("2024", RunConsumer(source).Trim(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "An unannotated helper is not scanned for side effects")]
    public void Case84()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Clock() => ReadClock();

                private static int ReadClock() => System.DateTime.Now.Second;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calculator.Clock());
                }
            }
            """;

        var result = RunGenerator(source);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
        Assert.Contains(
            HintNames(result),
            hintName => hintName.EndsWith("Clock.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A local function target is rejected with AUGUR021")]
    public void Case85()
    {
        var source = """
            using Augur;

            public static class Program
            {
                public static void Main()
                {
                    [CompileTime]
                    static int Twice(int x) => x * 2;
                    System.Console.WriteLine(Twice(21));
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
    public void Case86()
    {
        var source = """
            using Augur;

            public static class Program
            {
                public static void Main()
                {
                    [CompileTime]
                    static int Twice(int x) => x * 2;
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
    public void Case87()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Answer() => 42;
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
    public void Case88()
    {
        var source = """
            using Augur;

            public static class Box<T>
            {
                [CompileTime]
                public static int Inside(int x) => x + 41;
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

    [Fact(DisplayName = "A side effect target fails a real build with AUGUR012")]
    public void Case89()
    {
        var source = """
            using Augur;
            using System;

            public static class Calculator
            {
                [CompileTime]
                public static int Roll()
                {
                    return new Random().Next(1, 6);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calculator.Roll());
                }
            }
            """;

        // Without AUGUR012 the generator runs the method in the compiler, bakes the
        // number into the source and the build succeeds. The value is a fact about
        // that build, and nobody reading the source can tell.
        Action run = () => RunConsumer(source);
        var failure = Assert.Throws<InvalidOperationException>(run);
        Assert.Contains("AUGUR012", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A target that reads UtcNow is rejected with AUGUR012")]
    public void Case90()
    {
        var source = """
            using Augur;
            using System;

            public static class Report
            {
                [CompileTime]
                public static string Stamp()
                {
                    var now = DateTime.UtcNow;
                    return now.ToString(" yyyy-MM-dd ");
                }
            }
            """;

        var diagnostic = RunGenerator(source)
            .Diagnostics.Where(candidate =>
                string.Equals(candidate.Id, "AUGUR012", StringComparison.Ordinal)
            )
            .Single();
        Assert.Contains(
            "System.DateTime.UtcNow",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A target that creates a Guid is rejected with AUGUR012")]
    public void Case91()
    {
        var source = """
            using Augur;

            public static class Report
            {
                [CompileTime]
                public static string Id() => System.Guid.NewGuid().ToString();
            }
            """;

        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    // Augur checks the code written in the annotated method, not the code it
    // reaches. Walking the whole call graph would need every transitively called
    // method in the project, and the documentation says so.
    [Fact(DisplayName = "A target that delegates to an untouched helper is not checked")]
    public void Case92()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => Stamp().Year;

                private static System.DateTime Stamp() => System.DateTime.Now;
            }
            """;

        Assert.DoesNotContain(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    // A helper that is itself annotated is checked, so the same clock read is
    // caught when it is written in a frozen method.
    [Fact(DisplayName = "An annotated helper that reads the clock is rejected with AUGUR012")]
    public void Case93()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => Stamp().Year;

                [CompileTime]
                private static System.DateTime Stamp() => System.DateTime.Now;
            }
            """;

        Assert.Contains(
            RunGenerator(source).Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
    }

    // The list the generator rejects has to be the list the docs publish.
    [Fact(DisplayName = "The rejected calls are documented")]
    public void Case94()
    {
        var page = FindDoc("Augur.Docs", "rules", "AUGUR012.md");
        foreach (
            var name in new[]
            {
                "System.DateTime.Now",
                "System.DateTime.UtcNow",
                "System.DateTimeOffset.Now",
                "System.DateTimeOffset.UtcNow",
                "System.Random",
                "System.Guid.NewGuid",
                "System.IO.File",
                "System.IO.Directory",
                "System.IO.StreamReader",
                "System.IO.StreamWriter",
                "System.Environment",
                "System.Net.Http.HttpClient",
                "System.Diagnostics.Stopwatch",
                "System.Console",
            }
        )
        {
            Assert.Contains(name, page, StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "A foreign CompileTime attribute on a local function is not AUGUR021")]
    public void Case95()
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

    [Fact(DisplayName = "A method named nameof is not the nameof operator")]
    public void Case96()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Year() => nameof(System.DateTime.Now.Year);

                public static int Run()
                {
                    return Year();
                }

                private static int nameof(int value) => value;
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            HintNames(result),
            hintName => hintName.EndsWith("Year.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "A typeof type reference is not an external-state access")]
    public void Case97()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static string Name() => typeof(System.IO.File).Name;

                public static int Run()
                {
                    return Name().Length;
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

        var result = RunGenerator(source);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR012", StringComparison.Ordinal)
        );
        Assert.Contains(
            HintNames(result),
            hintName => hintName.EndsWith("Name.CompileTime.g.cs", StringComparison.Ordinal)
        );
    }

    private static string FindDoc(params string[] parts)
    {
        var directory =
            Path.GetDirectoryName(typeof(AugurTests).Assembly.Location)
            ?? Environment.CurrentDirectory;
        for (int hop = 0; hop < 8; hop++)
        {
            var candidate = Path.Combine(directory, Path.Join(parts));
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = Path.GetDirectoryName(directory) ?? directory;
        }

        throw new InvalidOperationException(
            "Could not find " + Path.Join(parts) + " from the test directory."
        );
    }
}
