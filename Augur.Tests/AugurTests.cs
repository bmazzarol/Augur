using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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

    // A compilation without System.Collections.Immutable, the reference a
    // netstandard2.0 or .NET Framework host may not have. A frozen dictionary
    // surface needs it, so the target is reported instead of frozen.
    private static GeneratorDriverRunResult RunGeneratorWithoutImmutable(string source)
    {
        var references = FrameworkReferences()
            .Where(reference =>
                !reference.Display.Contains(
                    "System.Collections.Immutable",
                    StringComparison.Ordinal
                )
            )
            .ToArray();
        var compilation = CSharpCompilation.Create(
            "Consumer",
            new[]
            {
                CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)),
            },
            references
        );
        return CSharpGeneratorDriver
            .Create(new AugurSourceGenerator())
            .RunGenerators(compilation)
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

    // Packs the generator into a throwaway folder and returns it. The package
    // is the real release artefact: everything the consumer gets rides in it.
    private static string PackAugur()
    {
        var packDirectory = Path.Combine(
            Path.GetTempPath(),
            "augur-pack-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(packDirectory);

        var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments =
                    "pack \""
                    + AugurE2EPaths.AugurProject
                    + "\" -o \""
                    + packDirectory
                    + "\" -p:IncludeSymbols=false",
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
                "dotnet pack failed (exit " + process.ExitCode + "): " + error + " | " + output
            );
        }

        return packDirectory;
    }

    private static string PackageVersion(string packDirectory)
    {
        var package = Directory.GetFiles(packDirectory, "Augur.*.nupkg").Single();
        return Path.GetFileNameWithoutExtension(package).Substring("Augur.".Length);
    }

    // Builds a scratch consumer that installs the packed Augur from a local
    // feed and nothing else: no Firebreak reference, no InterceptorsNamespaces
    // property. Whatever the consumer needs to intercept has to travel inside
    // the package, because that is all a real consumer ever installs.
    private static string RunPackageConsumer(string source, string packDirectory)
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "augur-package-e2e-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDirectory);

        File.WriteAllText(Path.Combine(tempDirectory, "Program.cs"), source);
        File.WriteAllText(
            Path.Combine(tempDirectory, "nuget.config"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
                + "<configuration>"
                + "<packageSources>"
                + "<clear />"
                + "<add key=\"local\" value=\""
                + packDirectory
                + "\" />"
                + "</packageSources>"
                + "</configuration>"
        );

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
                // The package version is fixed, so a stale copy in the global
                // package cache would shadow the freshly packed one. Restoring
                // into the throwaway folder keeps the test honest.
                + "    <RestorePackagesPath>$(MSBuildThisFileDirectory)packages</RestorePackagesPath>"
                + Environment.NewLine
                + "  </PropertyGroup>"
                + Environment.NewLine
                + "  <ItemGroup>"
                + Environment.NewLine
                + "    <PackageReference Include=\"Augur\" Version=\""
                + PackageVersion(packDirectory)
                + "\" />"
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
                "The installed Augur package failed to run (exit "
                    + process.ExitCode
                    + "): "
                    + error
                    + " | "
                    + output
            );
        }

        return output;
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

    [Fact(DisplayName = "Non constant argument is reported and runs at runtime")]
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

    [Fact(DisplayName = "Self recursive target freezes the constant call site")]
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

        // The recursive calls inside the body are part of the frozen
        // computation, so they are not reported; only an unfreezable call site
        // outside the body is.
        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.DoesNotContain(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR005", StringComparison.Ordinal)
        );

        var output = RunConsumer(source);
        Assert.Contains("55", output, StringComparison.Ordinal);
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
            using System;

            public struct Point
            {
                public int X;
                public Guid Id;
            }

            public static class Geometry
            {
                [CompileTime]
                public static Point MakePoint()
                {
                    return new Point { X = 1, Id = Guid.Empty };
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

    // A frozen number is written back as a literal, so it round trips only if the
    // serialiser prints enough digits to rebuild the same bits. Each line compares
    // the literal the interceptor returns with the value the compiler would have
    // computed at run time.
    [Fact(DisplayName = "Frozen numbers round trip bit for bit")]
    public void Case70()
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

    [Fact(DisplayName = "A local function target is rejected with AUGUR021")]
    public void Case71()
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
    public void Case72()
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
    public void Case73()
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
    public void Case74()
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

    // A package without Firebreak.dll beside the generator installs, restores
    // and builds: the compiler reports CS8785 as a warning, the program runs,
    // and nothing is frozen. The payload is checked here so the break is
    // caught before a consumer ever sees it.
    [Fact(DisplayName = "The package carries Firebreak beside the generator")]
    public void Case76()
    {
        var packDirectory = PackAugur();

        using var archive = ZipFile.OpenRead(
            Directory.GetFiles(packDirectory, "Augur.*.nupkg").Single()
        );

        Assert.Contains(
            archive.Entries,
            entry =>
                string.Equals(
                    entry.FullName,
                    "analyzers/dotnet/cs/Augur.dll",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            archive.Entries,
            entry =>
                string.Equals(
                    entry.FullName,
                    "analyzers/dotnet/cs/Firebreak.dll",
                    StringComparison.Ordinal
                )
        );
    }

    // The exit criteria for a silent failure: install the package into a
    // scratch project that references nothing else, and prove the call was
    // actually intercepted, not merely compiled.
    [Fact(DisplayName = "Installing the package intercepts the call")]
    public void Case77()
    {
        var packDirectory = PackAugur();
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

        var output = RunPackageConsumer(source, packDirectory);
        Assert.Contains("5", output, StringComparison.Ordinal);
        Assert.DoesNotContain("True", output, StringComparison.Ordinal);
    }

    // Packing without a build cannot stage the generator's dependencies, and a
    // package without them is the silent failure this issue exists for: the
    // pack has to refuse instead of shipping a green build that freezes nothing.
    [Fact(DisplayName = "Packing without a build fails loudly")]
    public void Case78()
    {
        var packDirectory = Path.Combine(
            Path.GetTempPath(),
            "augur-pack-nobuild-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(packDirectory);

        var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments =
                    "pack \""
                    + AugurE2EPaths.AugurProject
                    + "\" --no-build -o \""
                    + packDirectory
                    + "\" -p:IncludeSymbols=false",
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

        Assert.NotEqual(0, process.ExitCode);
        var combined = output + error;
        Assert.Contains("Firebreak.dll", combined, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A frozen and a runtime call site of the same method")]
    public void Case79()
    {
        var source = """
            using Augur;

            public static class Calc
            {
                [CompileTime]
                public static int Square(int n) => n * n;
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Calc.Square(9));
                    int runtime = 7;
                    System.Console.WriteLine(Calc.Square(runtime));
                }
            }
            """;

        // AUGUR005 is a warning: the runtime call site is left alone and runs
        // the original method, while the constant call site is still frozen.
        var augur005 = RunGenerator(source)
            .Diagnostics.Where(diagnostic =>
                string.Equals(diagnostic.Id, "AUGUR005", StringComparison.Ordinal)
            )
            .ToArray();
        Assert.Single(augur005);
        Assert.Equal(DiagnosticSeverity.Warning, augur005[0].Severity);

        var output = RunConsumer(source);
        Assert.Contains("81\n49", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "An inline asset under the cap freezes")]
    public void Case80()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "augur-asset-" + Guid.NewGuid().ToString("N") + ".bin"
        );
        File.WriteAllBytes(path, new byte[100]);

        var source = $$"""
            using System;
            using System.IO;
            using Augur;

            public static class Assets
            {
                [CompileTime]
                public static byte[] Load() => File.ReadAllBytes("{{path}}");
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Assets.Load().Length);
                }
            }
            """;

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.DoesNotContain(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR004", StringComparison.Ordinal)
        );

        var output = RunConsumer(source);
        Assert.EndsWith("100", output.TrimEnd(), StringComparison.Ordinal);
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

            public static class Assets
            {
                [CompileTime]
                public static byte[] Load() => File.ReadAllBytes("{{path}}");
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

    [Fact(DisplayName = "Enum result freezes to its member name")]
    public Task Case82()
    {
        var source = """
            using Augur;

            public enum Mode
            {
                Off,
                On,
            }

            public static class Selector
            {
                [CompileTime]
                public static Mode WhichMode(int n)
                {
                    return n == 3 ? Mode.On : Mode.Off;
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

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Frozen enum values are reproduced at runtime")]
    public void Case83()
    {
        var source = """
            using Augur;
            using System;

            public enum Mode
            {
                Off,
                On,
            }

            [Flags]
            public enum Access
            {
                None = 0,
                Read = 1,
                Write = 2,
            }

            public static class Selector
            {
                public static bool MethodRan;

                [CompileTime]
                public static Mode WhichMode(int n)
                {
                    MethodRan = true;
                    return n == 3 ? Mode.On : Mode.Off;
                }

                [CompileTime]
                public static Access Both() => Access.Read | Access.Write;

                [CompileTime]
                public static Mode Undefined() => (Mode)42;

                [CompileTime]
                public static Mode? Maybe(int n) => n == 1 ? Mode.On : null;
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Selector.WhichMode(3));
                    Console.WriteLine((int)Selector.Both());
                    Console.WriteLine((int)Selector.Undefined());
                    Console.WriteLine(Selector.Maybe(1)?.ToString() ?? "missing");
                    Console.WriteLine(Selector.Maybe(2)?.ToString() ?? "missing");
                    Console.WriteLine(Selector.MethodRan);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("On", output, StringComparison.Ordinal);
        Assert.Contains("3", output, StringComparison.Ordinal);
        Assert.Contains("42", output, StringComparison.Ordinal);
        Assert.Contains("On", output, StringComparison.Ordinal);
        Assert.Contains("missing", output, StringComparison.Ordinal);
        Assert.Contains("False", output, StringComparison.Ordinal);
        Assert.DoesNotContain("True", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A private enum in the signature is rejected with AUGUR015")]
    public void Case84()
    {
        var source = """
            using Augur;

            public static class Selector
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

            public static class Calc
            {
                [CompileTime]
                public static async Task<int> Touch()
                {
                    File.WriteAllText("{{path}}", "the build machine wrote this");
                    await Task.Yield();
                    return 1;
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

            public static class Calc
            {
                [CompileTime]
                public static async Task<int> Double(int n)
                {
                    await Task.Yield();
                    return n * 2;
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

            public static class Calc
            {
                [CompileTime]
                public static async void Fire()
                {
                    await Task.Yield();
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

            public static class Calc
            {
                [CompileTime(0, 10)]
                public static async Task<int> Double(int n)
                {
                    await Task.Yield();
                    return n * 2;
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

    [Fact(DisplayName = "A DateTime return freezes as a ticks literal")]
    public Task Case89()
    {
        var source = """
            using System;
            using Augur;

            public static class Schedule
            {
                [CompileTime]
                public static DateTime Deadline() =>
                    new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Utc);
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Schedule.Deadline());
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "The date and time types round-trip through the frozen value")]
    public void Case90()
    {
        var source = """
            using System;
            using Augur;

            public static class Clock
            {
                // The original methods set this when they run at runtime; a
                // frozen call site never runs them, so the counter stays zero.
                public static int Runs;

                [CompileTime]
                public static DateTime Deadline()
                {
                    Runs++;
                    return new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Utc)
                        .AddTicks(1234567);
                }

                [CompileTime]
                public static TimeSpan Gap()
                {
                    Runs++;
                    return TimeSpan.FromHours(2.5);
                }

                [CompileTime]
                public static DateOnly Day()
                {
                    Runs++;
                    return new DateOnly(2020, 1, 1);
                }

                [CompileTime]
                public static TimeOnly TimeOfDay()
                {
                    Runs++;
                    return TimeOnly.FromTimeSpan(TimeSpan.FromHours(2.5));
                }

                [CompileTime]
                public static DateTimeOffset Moment()
                {
                    Runs++;
                    return new DateTimeOffset(2020, 1, 1, 12, 30, 45, TimeSpan.FromHours(2));
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var frozen = Clock.Deadline();
                    var computed = new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Utc)
                        .AddTicks(1234567);
                    var gap = Clock.Gap();
                    var day = Clock.Day();
                    var timeOfDay = Clock.TimeOfDay();
                    var moment = Clock.Moment();

                    Console.WriteLine(frozen);
                    Console.WriteLine(computed);
                    Console.WriteLine(gap);
                    Console.WriteLine(day);
                    Console.WriteLine(timeOfDay);
                    Console.WriteLine(moment);
                    Console.WriteLine(
                        frozen == computed
                            && frozen.Kind == DateTimeKind.Utc
                            && frozen.Ticks == computed.Ticks
                    );
                    Console.WriteLine(
                        gap == TimeSpan.FromHours(2.5) && gap.Ticks == 90000000000
                    );
                    Console.WriteLine(day == new DateOnly(2020, 1, 1));
                    Console.WriteLine(
                        timeOfDay
                            == TimeOnly.FromTimeSpan(TimeSpan.FromHours(2.5))
                            && timeOfDay.Ticks == 90000000000
                    );
                    Console.WriteLine(
                        moment
                            == new DateTimeOffset(
                                2020, 1, 1, 12, 30, 45, TimeSpan.FromHours(2)
                            )
                            && moment.Offset == TimeSpan.FromHours(2)
                    );
                    Console.WriteLine(Clock.Runs);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("True\nTrue\nTrue\nTrue\nTrue\n0", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Read-only list results are generated as collection expressions")]
    public Task Case91()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Primes
            {
                [CompileTime]
                public static IReadOnlyList<int> UpTo(int limit)
                {
                    var result = new List<int>();
                    for (var candidate = 2; candidate <= limit; candidate++)
                    {
                        bool prime = true;
                        for (var divisor = 2; divisor * divisor <= candidate; divisor++)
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

                [CompileTime]
                public static IReadOnlyList<string> Tags() => new List<string>();
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(string.Join(",", Primes.UpTo(20)));
                    System.Console.WriteLine(Primes.Tags().Count);
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Read-only list results are frozen per call site")]
    public void Case92()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Catalog
            {
                [CompileTime]
                public static IReadOnlyList<string> Tags() => new List<string> { "a", "b" };
            }

            public class Program
            {
                public static void Main()
                {
                    var first = Catalog.Tags();
                    var second = Catalog.Tags();
                    Console.WriteLine(string.Join(",", first));
                    Console.WriteLine(string.Join(",", second));

                    // Each call site gets its own instance, so a caller who
                    // reaches past the interface cannot corrupt another's view.
                    Console.WriteLine(ReferenceEquals(first, second));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("a,b\na,b\nFalse", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A read-only list result cannot be mutated")]
    public void Case93()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Catalog
            {
                [CompileTime]
                public static IReadOnlyList<string> Tags() => new List<string> { "a", "b" };
            }

            public class Program
            {
                public static void Main()
                {
                    var tags = Catalog.Tags();

                    // The frozen value is an ImmutableArray, not a List, so the
                    // cast a mutable literal used to accept throws instead.
                    ((List<string>)tags).Add("c");
                    Console.WriteLine(string.Join(",", tags));
                }
            }
            """;

        var failure = Assert.Throws<InvalidOperationException>(() => RunConsumer(source));
        Assert.Contains("InvalidCastException", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Read-only dictionary results are generated as immutable literals")]
    public Task Case94()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Recipes
            {
                [CompileTime]
                public static IReadOnlyDictionary<string, int> Portions()
                    => new Dictionary<string, int> { ["salt"] = 1, ["pepper"] = 2 };

                [CompileTime]
                public static IReadOnlyDictionary<string, int> EmptyPortions()
                    => new Dictionary<string, int>();
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Recipes.Portions()["salt"]);
                    System.Console.WriteLine(Recipes.EmptyPortions().Count);
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Read-only dictionary results are frozen per call site")]
    public void Case95()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Recipes
            {
                [CompileTime]
                public static IReadOnlyDictionary<string, int> Portions()
                    => new Dictionary<string, int> { ["salt"] = 1, ["pepper"] = 2 };
            }

            public class Program
            {
                public static void Main()
                {
                    var first = Recipes.Portions();
                    var second = Recipes.Portions();
                    Console.WriteLine(first["salt"] + first["pepper"]);
                    Console.WriteLine(second.Count);
                    Console.WriteLine(ReferenceEquals(first, second));

                    // The frozen dictionary is immutable, so the indexer set a
                    // mutable literal used to accept throws instead.
                    try
                    {
                        ((Dictionary<string, int>)first)["sugar"] = 3;
                        Console.WriteLine("mutable");
                    }
                    catch (InvalidCastException)
                    {
                        Console.WriteLine("immutable");
                    }
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("3\n2\nFalse\nimmutable", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A frozen dictionary without System.Collections.Immutable is reported")]
    public void Case96()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Catalog
            {
                [CompileTime]
                public static IReadOnlyDictionary<string, int> Portions()
                    => new Dictionary<string, int> { ["a"] = 1 };
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Catalog.Portions()["a"]);
                }
            }
            """;

        var result = RunGeneratorWithoutImmutable(source);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR023", StringComparison.Ordinal)
        );

        // A refused target must not appear in the generated sources; the
        // attribute file the generator always injects is the only one left.
        Assert.Equal(new[] { "CompileTimeAttribute.g.cs" }, HintNames(result));
    }

    [Fact(DisplayName = "A read-only domain freezes its entries as collection expressions")]
    public Task Case97()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;

            public static class Grid
            {
                [CompileTime(0, 1)]
                public static IReadOnlyList<int> Row(int n) => new List<int> { n, n * 2 };
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(string.Join(",", Grid.Row(1)));
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "A read-only domain entry cannot be mutated")]
    public void Case98()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;

            public static class Grid
            {
                [CompileTime(0, 1)]
                public static IReadOnlyList<int> Row(int n) => new List<int> { n, n * 2 };
            }

            public class Program
            {
                public static void Main()
                {
                    var row = Grid.Row(1);
                    Console.WriteLine(string.Join(",", row));

                    // The domain entries are immutable literals too, so the
                    // cast a mutable literal used to accept throws instead.
                    try
                    {
                        ((List<int>)row).Add(99);
                        Console.WriteLine("mutable");
                    }
                    catch (InvalidCastException)
                    {
                        Console.WriteLine("immutable");
                    }
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("1,2\nimmutable", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Declared frozen collection types freeze as their own literal")]
    public Task Case99()
    {
        var source = """
            using Augur;
            using System.Collections.Generic;
            using System.Collections.Immutable;

            public static class Frozen
            {
                // A frozen declaration has a frozen body: the method's return
                // type admits no other conversion, so the body builds the
                // frozen type itself and Augur freezes it as the declaration
                // promises.
                [CompileTime]
                public static ImmutableArray<int> Array() => ImmutableArray.Create(1, 2);

                [CompileTime]
                public static ImmutableList<string> List() => ImmutableList.Create("a", "b");

                [CompileTime]
                public static ImmutableHashSet<int> Set() => ImmutableHashSet.Create(3);

                [CompileTime]
                public static ImmutableDictionary<string, int> Dictionary()
                    => ImmutableDictionary<string, int>.Empty.Add("a", 1);

                // A read-only declaration, however: the body builds a List and
                // the compiler selects a read-only type for the declaration.
                [CompileTime]
                public static IReadOnlyCollection<int> Collection() => new List<int> { 4, 5 };
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(string.Join(",", Frozen.Array()));
                    System.Console.WriteLine(string.Join(",", Frozen.List()));
                    System.Console.WriteLine(string.Join(",", Frozen.Set()));
                    System.Console.WriteLine(Frozen.Dictionary()["a"]);
                    System.Console.WriteLine(string.Join(",", Frozen.Collection()));
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Declared frozen collection results are frozen per call site")]
    public void Case100()
    {
        var source = """
            using Augur;
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;

            public static class Frozen
            {
                [CompileTime]
                public static ImmutableList<int> List() => ImmutableList.Create(1, 2);
            }

            public class Program
            {
                public static void Main()
                {
                    var first = Frozen.List();
                    var second = Frozen.List();
                    Console.WriteLine(string.Join(",", first) + "|" + string.Join(",", second));

                    // Each call site gets its own instance. ImmutableList is a
                    // class, so ReferenceEquals sees the real instances rather
                    // than boxing a value type, and it is True when the two
                    // results share one value.
                    Console.WriteLine(ReferenceEquals(first, second));

                    // The frozen value is an ImmutableList, not a List, so a
                    // caller reaching past the declaration throws instead.
                    try
                    {
                        ((List<int>)(object)first).Add(3);
                        Console.WriteLine("mutable");
                    }
                    catch (InvalidCastException)
                    {
                        Console.WriteLine("immutable");
                    }
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("1,2|1,2", output, StringComparison.Ordinal);
        Assert.Contains("\nFalse\n", output, StringComparison.Ordinal);
        Assert.Contains("immutable", output, StringComparison.Ordinal);
    }

    [Fact(
        DisplayName = "A serialization failure is reported located with the method name and reason"
    )]
    public void Case101()
    {
        var source = """
            using Augur;
            using System.Collections.Immutable;

            public static class Frozen
            {
                [CompileTime]
                public static ImmutableArray<int> Default() => default;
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

    [Fact(DisplayName = "Tuples, structs and classes freeze as literals")]
    public Task Case102()
    {
        var source = """
            using Augur;

            public readonly record struct Point(int X, int Y);

            public struct Vec
            {
                public int X;
                public int Y;
            }

            public class Person
            {
                public string Name = "";
                public int Age;
            }

            public static class Shapes
            {
                [CompileTime]
                public static (int, string) Origin() => (0, "zero");

                [CompileTime]
                public static Point Corner() => new Point(1, 2);

                [CompileTime]
                public static Vec Offset() => new Vec { X = 3, Y = 4 };

                [CompileTime]
                public static Person Alice() => new Person { Name = "alice", Age = 30 };
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Shapes.Origin());
                    System.Console.WriteLine(Shapes.Corner());
                    System.Console.WriteLine(Shapes.Offset().X);
                    System.Console.WriteLine(Shapes.Alice().Name);
                }
            }
            """;

        return Verify(RunGenerator(source));
    }

    [Fact(DisplayName = "Frozen tuples, structs and classes round-trip at runtime")]
    public void Case103()
    {
        var source = """
            using Augur;

            public readonly record struct Point(int X, int Y);

            public struct Vec
            {
                public int X;
                public int Y;
            }

            public class Person
            {
                public string Name = "";
                public int Age;
            }

            public static class Shapes
            {
                [CompileTime]
                public static (int, string) Origin() => (0, "zero");

                [CompileTime]
                public static Point Corner() => new Point(1, 2);

                [CompileTime]
                public static Vec Offset() => new Vec { X = 3, Y = 4 };

                [CompileTime]
                public static Person Alice() => new Person { Name = "alice", Age = 30 };
            }

            public class Program
            {
                public static void Main()
                {
                    var origin = Shapes.Origin();
                    System.Console.WriteLine(origin);

                    var corner = Shapes.Corner();
                    System.Console.WriteLine(corner);

                    var offset = Shapes.Offset();
                    System.Console.WriteLine(offset.X + "," + offset.Y);

                    var alice = Shapes.Alice();
                    System.Console.WriteLine(alice.Name + "," + alice.Age);

                    // A frozen class is a reference: each call site gets its
                    // own instance, so ReferenceEquals sees the copies apart.
                    var second = Shapes.Alice();
                    System.Console.WriteLine(ReferenceEquals(alice, second));

                    // A frozen struct is a value: the literal rebuilds it.
                    System.Console.WriteLine(corner == Shapes.Corner());
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains(
            "(0, zero)\nPoint { X = 1, Y = 2 }\n3,4\nalice,30\nFalse\nTrue",
            output,
            StringComparison.Ordinal
        );
    }
}
