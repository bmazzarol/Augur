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

public partial class AugurTests
{
    [Fact(DisplayName = "Read-only list results are generated as collection expressions")]
    public Task Case91()
    {
        var source = """
            using Augur;
            using Cases;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Primes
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Read-only list results are frozen per call site")]
    public void Case92()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Catalog
                {
                    [CompileTime]
                    public static IReadOnlyList<string> Tags() => new List<string> { "a", "b" };
                }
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
            using Cases;
            using System;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Catalog
                {
                    [CompileTime]
                    public static IReadOnlyList<string> Tags() => new List<string> { "a", "b" };
                }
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
            using Cases;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Recipes
                {
                    [CompileTime]
                    public static IReadOnlyDictionary<string, int> Portions()
                        => new Dictionary<string, int> { ["salt"] = 1, ["pepper"] = 2 };

                    [CompileTime]
                    public static IReadOnlyDictionary<string, int> EmptyPortions()
                        => new Dictionary<string, int>();
                }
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Read-only dictionary results are frozen per call site")]
    public void Case95()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Recipes
                {
                    [CompileTime]
                    public static IReadOnlyDictionary<string, int> Portions()
                        => new Dictionary<string, int> { ["salt"] = 1, ["pepper"] = 2 };
                }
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
            using Cases;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Catalog
                {
                    [CompileTime]
                    public static IReadOnlyDictionary<string, int> Portions()
                        => new Dictionary<string, int> { ["a"] = 1 };
                }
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

        // A refused target must not appear in the generated sources; the two
        // attribute files the generator always injects are the only ones left.
        Assert.Equal(
            new[]
            {
                VerifyGeneratorRun.AttributeHintName,
                VerifyGeneratorRun.InterceptsLocationHintName,
            },
            HintNames(result)
        );
    }

    [Fact(DisplayName = "A read-only domain freezes its entries as collection expressions")]
    public Task Case97()
    {
        var source = """
            using Augur;
            using Cases;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Grid
                {
                    [CompileTime(0, 1)]
                    public static IReadOnlyList<int> Row(int n) => new List<int> { n, n * 2 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(string.Join(",", Grid.Row(1)));
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "A read-only domain entry cannot be mutated")]
    public void Case98()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Grid
                {
                    [CompileTime(0, 1)]
                    public static IReadOnlyList<int> Row(int n) => new List<int> { n, n * 2 };
                }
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
            using Cases;
            using System.Collections.Generic;
            using System.Collections.Immutable;

            namespace Cases
            {
                public static partial class Frozen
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Declared frozen collection results are frozen per call site")]
    public void Case100()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;

            namespace Cases
            {
                public static partial class Frozen
                {
                    [CompileTime]
                    public static ImmutableList<int> List() => ImmutableList.Create(1, 2);
                }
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

    [Fact(DisplayName = "A consumer container sharing a framework name freezes as an object")]
    public void Case106()
    {
        var source = """
            using Augur;
            using Cases;

            namespace System.Collections.Generic
            {
                // A consumer type with the framework's name: the table must
                // not mistake it for List<T>, or the cast to IEnumerable
                // would throw and the freeze would crash the generator.
                public class List<T>
                {
                    public T Item;
                }
            }

            namespace Cases
            {
                public static partial class Holder
                {
                    [CompileTime]
                    public static global::System.Collections.Generic.List<int> Make()
                        => new global::System.Collections.Generic.List<int> { Item = 5 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Holder.Make().Item);
                }
            }
            """;

        var result = RunGenerator(source);

        // The freeze must not crash: without the identity check the lookalike
        // would be cast to IEnumerable and throw, reported as AD0001 with no
        // generated literal at all.
        Assert.DoesNotContain(
            result.Diagnostics,
            d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal)
        );
        var generated = string.Join(
            "\n",
            result
                .Results.SelectMany(generatorResult => generatorResult.GeneratedSources)
                .Select(source => source.SourceText.ToString())
        );
        Assert.Contains("Item = 5", generated, StringComparison.Ordinal);
    }

    // A dictionary built with a well-known comparer names it in the literal;
    // a set built with a comparer takes the named Empty.WithComparer form,
    // because a collection expression carries no comparer.
    private const string ComparerSource = """
        using Augur;
        using Cases;
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;

        namespace Cases
        {
            public static partial class Lookup
            {
                [CompileTime]
                public static IReadOnlyDictionary<string, int> CaseInsensitive()
                    => new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["on"] = 1 };

                [CompileTime]
                public static ImmutableHashSet<string> Names()
                    => ImmutableHashSet<string>.Empty
                        .WithComparer(StringComparer.OrdinalIgnoreCase)
                        .Add("on");
            }
        }

        public class Program
        {
            public static void Main()
            {
                System.Console.WriteLine(Lookup.CaseInsensitive()["ON"]);
                System.Console.WriteLine(Lookup.Names().Contains("ON"));
            }
        }
        """;

    [Fact(DisplayName = "A frozen collection keeps its comparer in the literal")]
    public Task Case111()
    {
        return Verify(RunGenerator(ComparerSource)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "A case-insensitive lookup survives the freeze")]
    public void Case112()
    {
        var output = RunConsumer(ComparerSource);
        Assert.Contains("1\nTrue", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A comparer that is neither named nor frozen is reported")]
    public void Case113()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Collections.Generic;

            public sealed class OpaqueComparer : IEqualityComparer<string>
            {
                private readonly int _factor;

                public OpaqueComparer(int factor)
                {
                    _factor = factor;
                }

                public bool Equals(string? x, string? y)
                    => string.Equals(x, y, StringComparison.Ordinal);

                public int GetHashCode(string obj) => obj.GetHashCode();
            }

            namespace Cases
            {
                public static partial class Lookup
                {
                    [CompileTime]
                    public static IReadOnlyDictionary<string, int> Weird()
                        => new Dictionary<string, int>(new OpaqueComparer(2)) { ["a"] = 1 };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Lookup.Weird()["a"]);
                }
            }
            """;

        var result = RunGenerator(source);

        // The refusal names the comparer's type, and the refused target must
        // not appear in the generated sources.
        Assert.Contains(
            result.Diagnostics,
            diagnostic =>
                string.Equals(diagnostic.Id, "AUGUR008", StringComparison.Ordinal)
                && diagnostic.GetMessage().Contains("OpaqueComparer", StringComparison.Ordinal)
        );
        Assert.Equal(
            new[]
            {
                VerifyGeneratorRun.AttributeHintName,
                VerifyGeneratorRun.InterceptsLocationHintName,
            },
            HintNames(result)
        );
    }
}
