using System;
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
    public void OriginalMethodIsNotCalledAtRuntime()
    {
        var source = """
            using Augur;

            public static class Calculator
            {
                [CompileTime]
                public static int Add(int a, int b)
                {
                    System.Console.WriteLine("original method running");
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

        var output = RunConsumer(source);
        Assert.Contains("5", output, StringComparison.Ordinal);
        Assert.DoesNotContain("original method running", output, StringComparison.Ordinal);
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
                [CompileTime]
                public static List<int> UpTo(int limit)
                {
                    Console.WriteLine("computing primes");
                    return new List<int> { 2, 3, 5, 7, 11, 13, 17, 19 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Primes.UpTo(20).Count);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("8", output, StringComparison.Ordinal);
        Assert.DoesNotContain("computing primes", output, StringComparison.Ordinal);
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
    public void ArrayResultIsRejected()
    {
        var source = """
            using Augur;

            public static class Primes
            {
                [CompileTime]
                public static int[] UpTo(int limit)
                {
                    return new int[] { 2, 3, 5 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Primes.UpTo(5).Length);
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
}
