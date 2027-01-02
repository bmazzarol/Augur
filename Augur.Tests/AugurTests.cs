using System.IO.Compression;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur.Tests;

public static class ModuleInit
{
    [ModuleInitializer]
    public static void Init()
    {
        VerifySourceGenerators.Initialize();

        // Auto-accept is opt-in through the environment so a plain run stays
        // strict: a snapshot mismatch fails unless the environment bar sets
        // Augur_AutoVerify, which rewrites the verified files in place for the
        // accept-all workflow after an intentional carrier change.
        if (IsAutoVerifyRequested())
        {
            VerifierSettings.AutoVerify();
        }
    }

    private static bool IsAutoVerifyRequested()
    {
        var value = Environment.GetEnvironmentVariable("Augur_AutoVerify");
        return value is not null
            && value.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
    }
}

public static class VerifyGeneratorRun
{
    public const string AttributeHintName = "CompileTimeAttribute.g.cs";

    public const string InterceptsLocationHintName = "InterceptsLocationAttribute.g.cs";

    public const string RewriteAttributeHintName = "CompileTimeRewriteAttribute.g.cs";

    /// <summary>
    /// The hint name of the injected ready-made stub.
    /// </summary>
    public const string UnrollsHintName = "Unrolls.g.cs";

    // The marker attribute, the rewrite marker and the interceptor attribute are
    // post-initialisation output, so every compilation gets them and every
    // snapshot would repeat the same text. Case110 asserts them once; the other
    // snapshots filter them out.
    public static SettingsTask WithoutInjectedAttribute(this SettingsTask settings)
    {
        return settings.IgnoreGeneratedResult(generated =>
            generated.HintName == AttributeHintName
            || generated.HintName == InterceptsLocationHintName
            || generated.HintName == RewriteAttributeHintName
            || generated.HintName == UnrollsHintName
        );
    }

    // The mirror of the above, for the one case that asserts the injected
    // declarations.
    public static SettingsTask WithInjectedAttributeOnly(this SettingsTask settings)
    {
        return settings.IgnoreGeneratedResult(generated =>
            generated.HintName != AttributeHintName
            && generated.HintName != InterceptsLocationHintName
            && generated.HintName != RewriteAttributeHintName
            && generated.HintName != UnrollsHintName
        );
    }
}

public partial class AugurTests
{
    private static MetadataReference[] FrameworkReferences()
    {
        return AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToArray();
    }

    private static CSharpCompilation CreateCompilation(string source, string? filePath = null)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>
        {
            CSharpSyntaxTree.ParseText(source, options, filePath),
        };

        // Only sources that delegate to the shared rewriter carry it: the ones
        // that do not gain nothing from it, and a compilation that cannot bind
        // the rewriter's types would fail the host compile around them.
        if (source.Contains("Loops.", StringComparison.Ordinal))
        {
            trees.Add(CSharpSyntaxTree.ParseText(LoopsSource, options, "Loops.cs"));
        }

        return CSharpCompilation.Create("Consumer", trees, FrameworkReferences());
    }

    private static GeneratorDriverRunResult RunGenerator(string source)
    {
        return CSharpGeneratorDriver
            .Create(new SourceGenerator())
            .RunGenerators(CreateCompilation(source))
            .GetRunResult();
    }

    // A file name the consumer chooses, so a test can put the source in a file
    // that carries a generated name.
    private static GeneratorDriverRunResult RunGenerator(string source, string filePath)
    {
        return CSharpGeneratorDriver
            .Create(new SourceGenerator())
            .RunGenerators(CreateCompilation(source, filePath))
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
            .Create(new SourceGenerator())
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

    // The shared rewriter the test sources delegate to: parse-based on purpose,
    // so the tests exercise the kernel and not substitution mechanics.
    private const string LoopsSource = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;

        // The shared rewriter the test sources delegate to. Substitution runs
        // through a syntax walker and is then re-parsed, so the emitted text
        // keeps its punctuation and only real references are swapped.
        internal static class Loops
        {
            internal static BlockSyntax Statement(
                LambdaExpressionSyntax template,
                ImmutableArray<ExpressionSyntax> values
            )
            {
                var statements = new global::System.Collections.Generic.List<StatementSyntax>();

                foreach (var value in values)
                {
                    statements.Add(
                        SyntaxFactory.ParseStatement(Substitute(template, value) + ";")
                    );
                }

                return SyntaxFactory.Block(statements);
            }

            internal static ExpressionSyntax Table(
                LambdaExpressionSyntax template,
                ImmutableArray<ExpressionSyntax> values
            )
            {
                var elements =
                    new global::System.Collections.Generic.List<CollectionElementSyntax>();

                foreach (var value in values)
                {
                    elements.Add(
                        SyntaxFactory.ExpressionElement(
                            (ExpressionSyntax)
                            SyntaxFactory.ParseExpression(Substitute(template, value))
                        )
                    );
                }

                return SyntaxFactory.CollectionExpression(SyntaxFactory.SeparatedList(elements));
            }

            private static string Substitute(
                LambdaExpressionSyntax template,
                ExpressionSyntax value
            ) => new Swap(Name(template), value).Visit(template.Body).ToString();

            private static string Name(LambdaExpressionSyntax template) =>
                template is SimpleLambdaExpressionSyntax simple
                    ? simple.Parameter.Identifier.ValueText
                    : ((ParenthesizedLambdaExpressionSyntax)template)
                        .ParameterList.Parameters[0]
                        .Identifier.ValueText;

            private sealed class Swap : CSharpSyntaxRewriter
            {
                private readonly string name;
                private readonly ExpressionSyntax replacement;

                internal Swap(string name, ExpressionSyntax replacement)
                {
                    this.name = name;
                    this.replacement = replacement;
                }

                public override SyntaxNode Visit(SyntaxNode node) =>
                    node is IdentifierNameSyntax identifier
                    && identifier.Identifier.ValueText == name
                        ? replacement
                        : base.Visit(node);
            }
        }
        """;

    // The injected ready-made rewriters are written against Roslyn, so every
    // consumer must have the Roslyn references on its path.
    private const string RoslynReferences =
        "    <PackageReference Include=\"Microsoft.CodeAnalysis.CSharp\" Version=\"5.12.0\" />";

    private static string RunConsumer(string source)
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "augur-e2e-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDirectory);

        File.WriteAllText(Path.Combine(tempDirectory, "Program.cs"), source);
        File.WriteAllText(Path.Combine(tempDirectory, "Loops.cs"), LoopsSource);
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
                + "    <InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>"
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
                + RoslynReferences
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

    // Builds a two-project consumer: libA freezes a domain, and libB
    // references it and unrolls the frozen values through the ready-made stub.
    // Both projects run Augur and treat warnings as errors, so the build is the
    // regression - a type conflict between the injected copies fails it. When
    // libA grants libB access to its internals, libB's injected Unrolls shadow
    // libA's compiled copy; the friend flag makes libB acknowledge the
    // shadowing with NoWarn so the build stays green. Without the grant the
    // copies never meet and no suppression is needed.
    private static string RunReferencingConsumer(string libASource, string libBSource, bool friend)
    {
        var root = Path.Combine(Path.GetTempPath(), "augur-cross-" + Guid.NewGuid().ToString("N"));
        var libADirectory = Path.Combine(root, "libA");
        var libBDirectory = Path.Combine(root, "libB");
        Directory.CreateDirectory(libADirectory);
        Directory.CreateDirectory(libBDirectory);

        var libAProject = Path.Combine(libADirectory, "libA.csproj");
        File.WriteAllText(Path.Combine(libADirectory, "Helper.cs"), libASource);
        File.WriteAllText(Path.Combine(libBDirectory, "Worker.cs"), libBSource);
        File.WriteAllText(Path.Combine(libBDirectory, "Loops.cs"), LoopsSource);

        var firebreakReference = File.Exists(AugurE2EPaths.FirebreakProject)
            ? "<ProjectReference Include=\""
                + AugurE2EPaths.FirebreakProject
                + "\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />"
            : "<PackageReference Include=\"Firebreak\" Version=\""
                + AugurE2EPaths.FirebreakVersion
                + "\" PrivateAssets=\"all\" IncludeAssets=\"runtime\" />";

        var augurReference =
            "<ProjectReference Include=\""
            + AugurE2EPaths.AugurProject
            + "\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />";

        File.WriteAllText(
            libAProject,
            "<Project Sdk=\"Microsoft.NET.Sdk\">"
                + Environment.NewLine
                + "  <PropertyGroup>"
                + Environment.NewLine
                + "    <TargetFramework>net10.0</TargetFramework>"
                + Environment.NewLine
                + "    <ImplicitUsings>enable</ImplicitUsings>"
                + Environment.NewLine
                + "    <InterceptorsNamespaces>$(InterceptorsNamespaces);LibA</InterceptorsNamespaces>"
                + Environment.NewLine
                + "    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>"
                + Environment.NewLine
                + "  </PropertyGroup>"
                + Environment.NewLine
                + "  <ItemGroup>"
                + Environment.NewLine
                + "    "
                + augurReference
                + Environment.NewLine
                + "    "
                + firebreakReference
                + Environment.NewLine
                + RoslynReferences
                + Environment.NewLine
                + "  </ItemGroup>"
                + Environment.NewLine
                + "</Project>"
        );

        File.WriteAllText(
            Path.Combine(libBDirectory, "libB.csproj"),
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
                + "    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>"
                + Environment.NewLine
                // A friend assembly sees libA's compiled internal Unrolls
                // beside libB's injected copy; the shadowing is acknowledged
                // so the build stays green.
                + (friend ? "    <NoWarn>$(NoWarn);CS0436</NoWarn>" + Environment.NewLine : "")
                + "    <InterceptorsNamespaces>$(InterceptorsNamespaces);LibB</InterceptorsNamespaces>"
                + Environment.NewLine
                + "  </PropertyGroup>"
                + Environment.NewLine
                + "  <ItemGroup>"
                + Environment.NewLine
                + "    "
                + augurReference
                + Environment.NewLine
                + "    "
                + firebreakReference
                + Environment.NewLine
                + "    <ProjectReference Include=\""
                + libAProject
                + "\" />"
                + Environment.NewLine
                + RoslynReferences
                + Environment.NewLine
                + "  </ItemGroup>"
                + Environment.NewLine
                + "</Project>"
        );

        var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = "run --project " + libBDirectory,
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
                "The referencing consumer failed to run (exit "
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
    // feed and nothing else: no Firebreak reference. The generator and its
    // dependencies travel inside the package; the only thing the consumer adds
    // is the opt-in line for its own receiver namespace, which is inherently
    // consumer-side because the package cannot know it.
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
                + "    <InterceptorsNamespaces>$(InterceptorsNamespaces);Cases</InterceptorsNamespaces>"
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b)
                    {
                        return a + b;
                    }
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Simple int returns intercepted value")]
    public void Case2()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b)
                    {
                        return a + b;
                    }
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
            using Cases;

            System.Console.WriteLine(Calculator.Add(2, 3));
            System.Console.WriteLine(Calculator.Pad(3));
            System.Console.WriteLine(Calculator.Pad(1000).Length);

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;

                    [CompileTime(0, 255)]
                    public static string Pad(int n) => new string('0', n);
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    public static bool OriginalMethodRan;

                    [CompileTime]
                    public static int Add(int a, int b)
                    {
                        OriginalMethodRan = true;
                        return a + b;
                    }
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
            using Cases;
            using System;
    
            namespace Cases
            {
                public static partial class Primes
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
            using Cases;
            using System;
    
            namespace Cases
            {
                public static partial class Primes
                {
                    public static bool MethodRan;

                    [CompileTime]
                    public static List<int> UpTo(int limit)
                    {
                        MethodRan = true;
                        return new List<int> { 2, 3, 5, 7, 11, 13, 17, 19 };
                    }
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
            using Cases;
    
            namespace Cases
            {
                public static partial class Lookup
                {
                    [CompileTime]
                    public static Dictionary<string, int> Build()
                    {
                        return new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
                    }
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
            using Cases;

            namespace Cases
            {
                public static partial class Messages
                {
                    [CompileTime]
                    public static string Greeting(string name)
                    {
                        return "hello " + name;
                    }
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
            using Cases;

            namespace Cases
            {
                public static partial class Primes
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
            using Cases;

            namespace Cases
            {
                public static partial class Lookup
                {
                    [CompileTime]
                    public static string? Name(int id)
                    {
                        return id == 1 ? "augur" : null;
                    }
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

    [Fact(DisplayName = "Overloads generate separate files")]
    public Task Case18()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Overloads are both intercepted")]
    public void Case19()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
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

    private static string GeneratedDomain(string source)
    {
        CSharpGeneratorDriver
            .Create(new SourceGenerator())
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

    [Fact(DisplayName = "Targets that normalize to the same file name get distinct files")]
    public void Case57()
    {
        var source = """
            using Augur;

            namespace A.B
            {
                public static partial class C
                {
                    [CompileTime(0, 2)]
                    public static int Value(int n) => n;
                }
            }

            namespace A_B
            {
                public static partial class C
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

        var driver = CSharpGeneratorDriver.Create(new SourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(
            CreateCompilation(source),
            out var generatedCompilation,
            out var diagnostics,
            TestContext.Current.CancellationToken
        );

        var interceptors = generatedCompilation
            .SyntaxTrees.Select(tree => tree.ToString())
            .Where(text =>
                text.Contains(
                    "CompilerServices.InterceptsLocationAttribute",
                    StringComparison.Ordinal
                )
            )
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
            using Cases;

            namespace Cases
            {
                public static partial class Fib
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
            using Cases;
            using System;

            namespace Cases
            {
                public static partial class Parts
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
            using Cases;

            namespace Cases
            {
                public static partial class OuterA
                {
                    public static partial class Calc
                    {
                        [CompileTime]
                        public static int Add(int value)
                        {
                            return value + 1;
                        }
                    }
                }
            }

            namespace Cases
            {
                public static partial class OuterB
                {
                    public static partial class Calc
                    {
                        [CompileTime]
                        public static int Add(int value)
                        {
                            return value + 2;
                        }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    public static bool OriginalMethodRan;

                    [CompileTime]
                    public static int Add(int a, int b)
                    {
                        OriginalMethodRan = true;
                        return a + b;
                    }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calc
                {
                    [CompileTime]
                    public static int Square(int n) => n * n;
                }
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

    [Fact(DisplayName = "The injected declarations are stable")]
    public Task Case110()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Add(int a, int b) => a + b;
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

        var generatorRun = RunGenerator(source);

        // The injected stub sits uncalled in this compilation - that is normal,
        // not a mistake to name: the exemption, pinned.
        Assert.DoesNotContain(
            generatorRun.Diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR032", StringComparison.Ordinal)
        );

        // The injected text - the marker attributes and the ready-made stub -
        // is identical in every run, so it is asserted here and filtered out of
        // the other snapshots.
        return Verify(generatorRun).WithInjectedAttributeOnly();
    }
}
