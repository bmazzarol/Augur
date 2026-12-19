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

    [Fact]
    public void ANameofIsNotASideEffect()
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

    [Fact]
    public void AStaticallyImportedClockReadIsRejectedWithAUGUR012()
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

    [Fact]
    public void AnImplicitNewIsRejectedWithAUGUR012()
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

    [Fact]
    public void AStaticallyImportedFileCallIsRejectedWithAUGUR012()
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

    [Fact]
    public void ARejectedTargetDoesNotRunThroughAnAcceptedOne()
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

    [Fact]
    public Task SimpleIntReturns()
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

    [Fact]
    public void SimpleIntReturnsInterceptedValue()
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

    [Fact]
    public void TopLevelStatementsAreIntercepted()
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

    [Fact]
    public void OriginalMethodIsNotCalledAtRuntime()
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

    [Fact]
    public void ListResultIsGenerated()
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

    [Fact]
    public void ListResultUsesGeneratedCache()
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

    [Fact]
    public void DictionaryResultIsGenerated()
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

    [Fact]
    public void StringResultIsGenerated()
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

    [Fact]
    public void NestedAugurCallsAreInlined()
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

    [Fact]
    public void NullableResultIsGenerated()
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

    [Fact]
    public void GenericMethodIsRejected()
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

    [Fact]
    public void NonStaticMethodIsRejected()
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

    [Fact]
    public void ArrayResultIsFrozen()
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

    [Fact]
    public void FrozenValuesAreNotSharedBetweenCallSites()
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

    [Fact]
    public void OversizedFrozenValueIsRejected()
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

    [Fact]
    public void NonConstantArgumentIsRejected()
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

    [Fact]
    public void ThrowDuringExecutionProducesDiagnostic()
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

    [Fact]
    public Task OverloadsGenerateSeparateFiles()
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

    [Fact]
    public void OverloadsAreBothIntercepted()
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

    [Fact]
    public void DomainTableAnswersRuntimeArguments()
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

    [Fact]
    public Task DomainGeneratesATableAndABoundsCheck()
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

    [Fact]
    public void ArgumentOutsideTheDomainFallsBackToTheRealMethod()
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

    [Fact]
    public void DomainWithTwoParametersIsRejected()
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

    [Fact]
    public void OversizedDomainIsRejected()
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

    [Fact]
    public void SelfRecursiveTargetWithADomainIsFrozen()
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

    [Fact]
    public void InvertedDomainIsRejected()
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

    [Fact]
    public void NegativeDomainIsIndexedFromTheLowerBound()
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

    [Fact]
    public void ADomainOnANarrowParameterTypeStillIntercepts()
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

    [Fact]
    public void ACharParameterDomainIsIndexedByItsCodePoint()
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

    [Fact]
    public void DomainWithMutableResultsBuildsAFreshValuePerCall()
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

    [Fact]
    public void ADomainEmitsOneTableAndOneBoundsCheck()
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

    [Fact]
    public void EnumMemberBoundsHaveToBeCastToInteger()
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

    [Fact]
    public void NarrowIntegralDomainBoundsAreReadAsConstants()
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

    [Fact]
    public void SignedByteDomainBoundsAreReadAsConstants()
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

    [Fact]
    public void PropertyAssignmentBoundsBindToTheirProperties()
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

    [Fact]
    public void PositionalBoundsFillTheParametersNamedBoundsLeaveEmpty()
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

    [Fact]
    public void AnUnrelatedAttributeSpelledCompileTimeDoesNotStealTheDomain()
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

    [Fact]
    public void DomainWithOnlyOneBoundIsRejected()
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

    [Fact]
    public void ADomainThatCoversTheWholeParameterTypeStillFallsBackSafely()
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

    [Fact]
    public void TheWidestAllowedDomainIsFrozen()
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

    [Fact]
    public void ADomainOnAReferenceParameterIsRejected()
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

    [Fact]
    public void ADomainOnARefParameterIsRejected()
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

    [Fact]
    public void ADomainOnAParameterWithADefaultValueIsRejected()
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
    [Fact]
    public void ADomainThatCoversEveryValueOfTheArgumentStillCompiles()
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
    [Fact]
    public void ACharDomainWritesSwitchArmsTheArgumentTypeAccepts()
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

    [Fact]
    public void ADomainAtTheBottomOfIntIsRenderedWithoutOverflow()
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
    [Fact]
    public void PropertyBoundsOverrideTheConstructorBounds()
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

    [Fact]
    public void NamedConstructorBoundsAreReadInOrder()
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

    [Fact]
    public void AFrozenDictionaryKeepsItsEntriesButNotItsComparer()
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

    [Fact]
    public void DomainBoundsTheParameterTypeCannotHoldAreRejected()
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

    [Fact]
    public void DomainBoundsAtTheLimitOfTheParameterTypeAreAccepted()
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

    [Fact]
    public void ConstantDomainBoundsAreReadFromTheConstant()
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

    [Fact]
    public void NamedDomainBoundsBindToTheirConstructorParameters()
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

    [Fact]
    public void AQualifiedAttributeStillCarriesItsDomain()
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

    [Fact]
    public void MultidimensionalArrayResultsAreRejectedBeforeSerialization()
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

    [Fact]
    public void TargetsThatNormalizeToTheSameFileNameGetDistinctFiles()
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

    [Fact]
    public void SelfRecursiveTargetIsRejected()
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

    [Fact]
    public void CompileTimeCallsInsideATargetBodyAreFrozen()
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

    [Fact]
    public void SameNamedNestedTypesDoNotCollide()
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

    [Fact]
    public void UnsupportedReturnTypeIsRejected()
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

    [Fact]
    public void PrivateTargetIsRejectedWithAUGUR015()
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

    [Fact]
    public void TargetInAPrivateNestedTypeIsRejectedWithAUGUR015()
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

    [Fact]
    public void TargetInAFileScopedTypeIsRejectedWithAUGUR015()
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

    [Fact]
    public void ProtectedTargetIsRejectedWithAUGUR015()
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

    [Fact]
    public void TheAccessibilityDiagnosticPointsAtTheAttribute()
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

    [Fact]
    public void APrivateTargetFailsARealBuildWithAUGUR015()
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

    [Fact]
    public void InternalTargetIsFrozen()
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

    [Fact]
    public void PrivateHelperCalledByATargetStillFreezes()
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

    [Fact]
    public void ATargetThatReadsTheClockIsRejectedWithAUGUR012()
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

    [Fact]
    public void ATargetThatWritesAFileIsRejectedWithAUGUR012()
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

    [Fact]
    public void ATargetThatUsesRandomIsRejectedWithAUGUR012()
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

    [Fact]
    public void ATargetThatReadsTheEnvironmentIsRejectedWithAUGUR012()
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

    [Fact]
    public void ATargetThatPrintsToTheConsoleIsRejectedWithAUGUR012()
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

    [Fact]
    public void TheSideEffectDiagnosticNamesTheOffendingCall()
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

    [Fact]
    public void TheSideEffectDiagnosticPointsAtTheAttribute()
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

    [Fact]
    public void ADateWrittenAsALiteralIsNotASideEffect()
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

    [Fact]
    public void AnUnannotatedHelperIsNotScannedForSideEffects()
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

    [Fact]
    public void ASideEffectTargetFailsARealBuildWithAUGUR012()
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

    [Fact]
    public void ATargetThatReadsUtcNowIsRejectedWithAUGUR012()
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

    [Fact]
    public void ATargetThatCreatesAGuidIsRejectedWithAUGUR012()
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
    [Fact]
    public void ATargetThatDelegatesToAnUntouchedHelperIsNotChecked()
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
    [Fact]
    public void AnAnnotatedHelperThatReadsTheClockIsRejectedWithAUGUR012()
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
    [Fact]
    public void TheRejectedCallsAreDocumented()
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
