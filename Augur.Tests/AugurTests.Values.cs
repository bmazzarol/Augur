namespace Augur.Tests;

public partial class AugurTests
{
    [Fact(DisplayName = "Array result is frozen")]
    public void Case13()
    {
        var source = """
            using Augur;
            using Cases;
            using System;

            namespace Cases
            {
                public static partial class Squares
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
            using Cases;
            using System;

            namespace Cases
            {
                public static partial class Squares
                {
                    [CompileTime]
                    public static int[] UpTo(int count)
                    {
                        return new int[] { 1, 2, 3 };
                    }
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

    // A frozen number is written back as a literal, so it round trips only if the
    // serialiser prints enough digits to rebuild the same bits. Each line compares
    // the literal the interceptor returns with the value the compiler would have
    // computed at run time.
    [Fact(DisplayName = "Frozen numbers round trip bit for bit")]
    public void Case70()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Numbers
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

        var diagnostics = RunGenerator(source).Diagnostics;
        Assert.DoesNotContain(
            diagnostics,
            diagnostic => string.Equals(diagnostic.Id, "AUGUR004", StringComparison.Ordinal)
        );

        var output = RunConsumer(source);
        Assert.EndsWith("100", output.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Enum result freezes to its member name")]
    public Task Case82()
    {
        var source = """
            using Augur;
            using Cases;

            public enum Mode
            {
                Off,
                On,
            }

            namespace Cases
            {
                public static partial class Selector
                {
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Frozen enum values are reproduced at runtime")]
    public void Case83()
    {
        var source = """
            using Augur;
            using Cases;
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

            namespace Cases
            {
                public static partial class Selector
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

    [Fact(DisplayName = "A DateTime return freezes as a ticks literal")]
    public Task Case89()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Schedule
                {
                    [CompileTime]
                    public static DateTime Deadline() =>
                        new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Utc);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Schedule.Deadline());
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "The date and time types round-trip through the frozen value")]
    public void Case90()
    {
        var source = """
            using System;
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Clock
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

    [Fact(DisplayName = "Tuples, structs and classes freeze as literals")]
    public Task Case102()
    {
        var source = """
            using Augur;
            using Cases;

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

            namespace Cases
            {
                public static partial class Shapes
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

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Frozen tuples, structs and classes round-trip at runtime")]
    public void Case103()
    {
        var source = """
            using Augur;
            using Cases;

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

            namespace Cases
            {
                public static partial class Shapes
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

    [Fact(DisplayName = "Named arguments freeze with their names")]
    public void Case104()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Score(int a, int b) => a * 10 + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    // The named call means a = 2, b = 1: 21. A wrapper that
                    // replayed the arguments positionally would freeze 12 at
                    // this call site instead.
                    System.Console.WriteLine(Calculator.Score(b: 1, a: 2));
                    System.Console.WriteLine(Calculator.Score(1, 2));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("21\n12", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Argument text containing the delimiter does not collide")]
    public void Case105()
    {
        var source = """
            using Augur;
            using Cases;

            namespace Cases
            {
                public static partial class Calculator
                {
                    [CompileTime]
                    public static int Score(int a, int b) => a * 10 + b;
                }
            }

            public class Program
            {
                public static void Main()
                {
                    // Joined with the delimiter both argument lists read
                    // "1|2|3"; the group key must tell them apart, or the
                    // second call site receives the first one's literal.
                    System.Console.WriteLine(Calculator.Score(1|2, 3));
                    System.Console.WriteLine(Calculator.Score(1, 2|3));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("33\n13", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Record classes and constructor-only classes freeze as literals")]
    public Task Case107()
    {
        var source = """
            using Augur;
            using Cases;

            public record class Contact(string Name, string Email);

            public class Order
            {
                public Order(string sku, int count)
                {
                    Sku = sku;
                    Count = count;
                }

                public string Sku;
                public int Count;
                public string Note = "";
            }

            public class Money
            {
                public readonly decimal Amount;
                public string Currency = "";

                public Money(decimal amount)
                {
                    Amount = amount;
                }
            }

            namespace Cases
            {
                public static partial class Shop
                {
                    [CompileTime]
                    public static Contact Alice() => new Contact("alice", "alice@example.com");

                    [CompileTime]
                    public static Order First() => new Order("sku", 2) { Note = "rush" };

                    [CompileTime]
                    public static Money Price() => new Money(1.5m) { Currency = "USD" };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    System.Console.WriteLine(Shop.Alice());
                    System.Console.WriteLine(Shop.First().Note);
                    System.Console.WriteLine(Shop.Price().Currency);
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Constructor-only classes and record classes round-trip at runtime")]
    public void Case108()
    {
        var source = """
            using Augur;
            using Cases;

            public record class Contact(string Name, string Email);

            public class Order
            {
                public Order(string sku, int count)
                {
                    Sku = sku;
                    Count = count;
                }

                public string Sku;
                public int Count;
                public string Note = "";
            }

            public class Money
            {
                public readonly decimal Amount;
                public string Currency = "";

                public Money(decimal amount)
                {
                    Amount = amount;
                }
            }

            namespace Cases
            {
                public static partial class Shop
                {
                    [CompileTime]
                    public static Contact Alice() => new Contact("alice", "alice@example.com");

                    [CompileTime]
                    public static Order First() => new Order("sku", 2) { Note = "rush" };

                    [CompileTime]
                    public static Money Price() => new Money(1.5m) { Currency = "USD" };
                }
            }

            public class Program
            {
                public static void Main()
                {
                    var alice = Shop.Alice();
                    System.Console.WriteLine(alice.Name + "," + alice.Email);

                    var order = Shop.First();
                    System.Console.WriteLine(order.Sku + "," + order.Count + "," + order.Note);

                    var price = Shop.Price();
                    System.Console.WriteLine(price.Amount + "," + price.Currency);

                    // A frozen class is a reference: each call site gets its
                    // own instance.
                    var second = Shop.Price();
                    System.Console.WriteLine(ReferenceEquals(price, second));
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains(
            "alice,alice@example.com\nsku,2,rush\n1.5,USD\nFalse",
            output,
            StringComparison.Ordinal
        );
    }

    [Fact(DisplayName = "A Guid result freezes as a Parse literal")]
    public Task Case120()
    {
        var source = """
            using Augur;
            using Cases;
            using System;

            namespace Cases
            {
                public static partial class Ids
                {
                    [CompileTime]
                    public static Guid Issue() => new Guid("2d0e1b78-4f6a-4b7c-9d3e-8f1a2b3c4d5e");
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Ids.Issue());
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Parse contract values round-trip at runtime")]
    public void Case121()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Numerics;

            namespace Cases
            {
                public static partial class Values
                {
                    // The original methods set this when they run at runtime;
                    // a frozen call site never runs them, so the counter stays
                    // zero.
                    public static int Runs;

                    [CompileTime]
                    public static Guid Issue()
                    {
                        Runs++;
                        return new Guid("2d0e1b78-4f6a-4b7c-9d3e-8f1a2b3c4d5e");
                    }

                    [CompileTime]
                    public static Guid? MaybeIssue()
                    {
                        Runs++;
                        return new Guid("00000000-0000-0000-0000-000000000001");
                    }

                    [CompileTime]
                    public static IntPtr Handle()
                    {
                        Runs++;
                        return new IntPtr(42);
                    }

                    [CompileTime]
                    public static Int128 Big()
                    {
                        Runs++;
                        return Int128.Parse("170141183460469231731687303715884105727");
                    }

                    [CompileTime]
                    public static Half Ratio()
                    {
                        Runs++;
                        return (Half)1.5;
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Values.Issue() == new Guid("2d0e1b78-4f6a-4b7c-9d3e-8f1a2b3c4d5e"));
                    Console.WriteLine(Values.MaybeIssue() == new Guid("00000000-0000-0000-0000-000000000001"));
                    Console.WriteLine(Values.Handle() == new IntPtr(42));
                    Console.WriteLine(Values.Big() == Int128.Parse("170141183460469231731687303715884105727"));
                    Console.WriteLine(Values.Ratio() == (Half)1.5);
                    Console.WriteLine(Values.Runs);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("True\nTrue\nTrue\nTrue\nTrue\n0", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A Rune result freezes through the UTF-8 parse helper")]
    public Task Case122()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Text;

            namespace Cases
            {
                public static partial class Glyphs
                {
                    [CompileTime]
                    public static Rune Smile() => new Rune(0x1F600);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Glyphs.Smile());
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Rune and Version round-trip at runtime")]
    public void Case123()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Text;

            namespace Cases
            {
                public static partial class Glyphs
                {
                    public static int Runs;

                    [CompileTime]
                    public static Rune Smile()
                    {
                        Runs++;
                        return new Rune(0x1F600);
                    }

                    [CompileTime]
                    public static Rune Euro()
                    {
                        Runs++;
                        return new Rune('\u20AC');
                    }

                    [CompileTime]
                    public static Rune Null()
                    {
                        Runs++;
                        return new Rune(0);
                    }

                    [CompileTime]
                    public static Version Build()
                    {
                        Runs++;
                        return new Version(10, 0, 404);
                    }

                    [CompileTime]
                    public static Version Bare()
                    {
                        Runs++;
                        return new Version();
                    }
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Glyphs.Smile() == new Rune(0x1F600));
                    Console.WriteLine(Glyphs.Euro() == new Rune('\u20AC'));
                    Console.WriteLine(Glyphs.Null() == new Rune(0));
                    Console.WriteLine(Glyphs.Build() == new Version(10, 0, 404));
                    Console.WriteLine(Glyphs.Bare() == new Version());
                    Console.WriteLine(Glyphs.Runs);
                }
            }
            """;

        var output = RunConsumer(source);
        Assert.Contains("True\nTrue\nTrue\nTrue\nTrue\n0", output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A domain of Rune entries freezes through the helper")]
    public Task Case124()
    {
        var source = """
            using Augur;
            using Cases;
            using System;
            using System.Text;

            namespace Cases
            {
                public static partial class Glyphs
                {
                    [CompileTime(0, 2)]
                    public static Rune Glyph(int i) => new Rune(0x1F600 + i);
                }
            }

            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine(Glyphs.Glyph(1));
                }
            }
            """;

        return Verify(RunGenerator(source)).WithoutInjectedAttribute();
    }

    [Fact(DisplayName = "Duck-typed TryParse shapes freeze through per-type helpers")]
    public async Task Case126()
    {
        var source = """
            using Augur;
            using Cases;
            using System;

            namespace Cases
            {
                // A user struct with the well-known TryParse shape and no
                // interface at all: the duck-typed path needs no commitment
                // to a BCL interface.
                public struct Port
                {
                    public int Number;

                    public override string ToString() => Number.ToString();

                    public static bool TryParse(string text, out Port result)
                    {
                        if (int.TryParse(text, out var number))
                        {
                            result = new Port { Number = number };
                            return true;
                        }

                        result = default;
                        return false;
                    }
                }

                // The IParsable form of the shape: the parse contract is one
                // instance of the family, so it freezes through the same
                // helper machinery.
                public struct Weight : IParsable<Weight>
                {
                    public int Kilograms;

                    public override string ToString() => Kilograms.ToString();

                    public static Weight Parse(string text, IFormatProvider provider) =>
                        new Weight { Kilograms = int.Parse(text) };

                    public static bool TryParse(
                        string? text,
                        IFormatProvider provider,
                        out Weight result
                    )
                    {
                        if (int.TryParse(text, out var kilograms))
                        {
                            result = new Weight { Kilograms = kilograms };
                            return true;
                        }

                        result = default;
                        return false;
                    }
                }

                public static partial class Loads
                {
                    // The original methods set this when they run at runtime;
                    // a frozen call site never runs them, so the counter stays
                    // zero.
                    public static int Runs;

                    [CompileTime]
                    public static Port Listen()
                    {
                        Runs++;
                        return new Port { Number = 8080 };
                    }

                    [CompileTime]
                    public static Weight Carry()
                    {
                        Runs++;
                        return new Weight { Kilograms = 80 };
                    }
                }

                public class Program
                {
                    public static void Main()
                    {
                        // The consumer never runs the originals: the frozen
                        // helpers rebuild the values and print them.
                        Console.WriteLine(Loads.Listen().Number == 8080);
                        Console.WriteLine(Loads.Carry().Kilograms == 80);
                        Console.WriteLine(Loads.Runs);
                    }
                }
            }
            """;

        var run = RunGenerator(source);
        await Verify(run).WithoutInjectedAttribute();
        Assert.Contains("True\nTrue\n0", RunConsumer(source), StringComparison.Ordinal);
    }
}
