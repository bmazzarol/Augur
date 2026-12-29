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
    [Fact(DisplayName = "Domain table answers runtime arguments")]
    public void Case20()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 10)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public partial class Calculator
                {
                    [CompileTime(0, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Calculator.SquarePlusOne(2));
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "A mutable domain writes switch arms so callers do not share the table")]
    public Task Case22()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Rule
                {
                    [CompileTime('a', 'c')]
                    public static char[] Match(char letter)
                    {
                        return new char[] { letter };
                    }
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Argument outside the domain falls back to the real method")]
    public void Case23()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 10)]
                    public static int SquareWithOffset(int n, int offset) => n * n + offset;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 5000)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Fib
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(10, 0)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(-2, 2)]
                    public static int SignedSquare(int n) => n * n;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 255)]
                    public static int Square(byte n) => n * n;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime('a', 'c')]
                    public static char Upper(char n) => char.ToUpper(n);
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 1, 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < 0 || n > 3)", generated, StringComparison.Ordinal);
        Assert.Contains(
            "return global::Cases.Calculator.SquarePlusOne(n);",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Enum member bounds have to be cast to integer")]
    public void Case33()
    {
        var source = """
            using Augur;
            using Cases;

            public enum Size
            {
                Small = 1,
                Large = 3,
            }

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime((int)Size.Small, (int)Size.Large)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Narrow integral domain bounds are read as constants")]
    public void Case34()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    const ushort End = 3;

                    [CompileTime(0, End)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 1, 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Signed byte domain bounds are read as constants")]
    public void Case35()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    const sbyte Start = -2;
                    const sbyte End = 2;

                    [CompileTime(Start, End)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 5, 2, 1, 2, 5 };",
            generated,
            StringComparison.Ordinal
        );
        Assert.Contains("if (n < -2 || n > 2)", generated, StringComparison.Ordinal);
        Assert.Contains(
            "SquarePlusOne_int_domain_0[(int)(n + 2)]",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Property assignment bounds bind to their properties")]
    public void Case36()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(Max = 3, Min = 1)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 2, 5, 10 };",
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(min: 1, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 2, 5, 10 };",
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
            using Cases;

            namespace Other
            {
                public class CompileTimeAttribute : System.Attribute { }
            }

            namespace Cases
            {
                public static partial class Calculator
                {
                    [Other.CompileTime]
                    [CompileTime(1, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 2, 5, 10 };",
            generated,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "Domain with only one bound is rejected")]
    public void Case39()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(Min = 1)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Digits
                {
                    [CompileTime(byte.MinValue, byte.MaxValue)]
                    public static int Squared(byte b) => b * b;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Table
                {
                    [CompileTime(0, 4095)]
                    public static int PlusOne(int n) => n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Text
                {
                    [CompileTime(0, 3)]
                    public static int LengthOf(string value) => value.Length;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 3)]
                    public static int DoubledInPlace(ref int n) => n * 2;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 3)]
                    public static int PlusOne(int n = 1) => n + 1;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Table
                {
                    public static bool MethodRan;

                    [CompileTime(0, 255)]
                    public static byte[] Bytes(byte value)
                    {
                        MethodRan = true;
                        return new byte[] { value };
                    }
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
            using Cases;

            namespace Cases
            {
                public static partial class Rule
                {
                    [CompileTime('a', 'c')]
                    public static char[] Match(char letter)
                    {
                        return new char[] { letter };
                    }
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
            using Cases;

            namespace Cases
            {
                public static partial class Edge
                {
                    public static bool MethodRan;

                    [CompileTime(int.MinValue, int.MinValue + 2)]
                    public static int Describe(int value)
                    {
                        MethodRan = true;
                        return value == int.MinValue ? -1 : 1;
                    }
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
            using Cases;
            using System;

            namespace Cases
            {
                public partial class Clamped
                {
                    [CompileTime(0, 3, Max = 2)]
                    public static int Twice(int value)
                    {
                        return value * 2;
                    }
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
            using Cases;

            namespace Cases
            {
                public partial class Clamped
                {
                    [CompileTime(min: 1, max: 4)]
                    public static int Twice(int value)
                    {
                        return value * 2;
                    }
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

    [Fact(DisplayName = "A frozen dictionary keeps its entries and its comparer")]
    public void Case50()
    {
        var source = """
            using Augur;
            using Cases;
            using System.Collections.Generic;

            namespace Cases
            {
                public static partial class Lookup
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
        // The frozen literal names the comparer the method gave the
        // dictionary, so the case-insensitive lookup survives the freeze.
        Assert.Contains("on kept", output, StringComparison.Ordinal);
        Assert.Contains("ON kept", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Domain bounds the parameter type cannot hold are rejected")]
    public void Case51()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(-1, 1)]
                    public static int[] Window(byte n) => new int[] { n };
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(0, 255)]
                    public static int Square(byte n) => n * n;
                }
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    const int Upper = 3;

                    [CompileTime(0, Upper)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 1, 2, 5, 10 };",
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime(max: 3, min: 1)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
            "private static readonly int[] SquarePlusOne_int_domain_0 = new int[] { 2, 5, 10 };",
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
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [global::Augur.CompileTime(0, 3)]
                    public static int SquarePlusOne(int n) => n * n + 1;
                }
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
}
