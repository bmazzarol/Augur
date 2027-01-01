using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Firebreak;

// The tests below hand the serializer inline constant arrays as the very
// values they serialise. CA1861 wants those hoisted into static readonly
// fields, and MA0008 wants a StructLayout on every test struct, and S4487
// wants the test structs' readonly fields read in code: none of that is the
// point of test data, so the rules are off here.
#pragma warning disable CA1861, MA0008, S4487

namespace Augur.Tests;

// The end-to-end cases prove interception through a consumer process, which
// the coverage report cannot see: the generator runs inside the child
// compiler, not inside this test run. These unit tests pin the serializer
// directly, so every literal form and every refusal is covered in process.
public class SerializerTests
{
    private static string Serialize(object? value)
    {
        var result = Serializer.Serialize(value);
        Assert.True(result.IsOk, "expected the serializer to succeed");
        return result.Unwrap();
    }

    private static string Serialize(object? value, FrozenSurface surface)
    {
        var result = Serializer.Serialize(value, surface);
        Assert.True(result.IsOk, "expected the serializer to succeed");
        return result.Unwrap();
    }

    private static GenerationError Failure(object? value)
    {
        var result = Serializer.Serialize(value);
        Assert.True(result.IsErr, "expected the serializer to fail");
        var error = Assert.IsType<Err<string>>(result).Errors[0];
        Assert.Equal("AUGUR008", error.Descriptor.Id);
        return error;
    }

    private static GenerationError Failure(object? value, FrozenSurface surface)
    {
        var result = Serializer.Serialize(value, surface);
        Assert.True(result.IsErr, "expected the serializer to fail");
        var error = Assert.IsType<Err<string>>(result).Errors[0];
        Assert.Equal("AUGUR008", error.Descriptor.Id);
        return error;
    }

    [Fact(DisplayName = "Primitives serialize to their C# literal form")]
    public void Case1()
    {
        Assert.Equal("true", Serialize(true));
        Assert.Equal("false", Serialize(false));
        Assert.Equal("(byte)200", Serialize((byte)200));
        Assert.Equal("(sbyte)-100", Serialize((sbyte)-100));
        Assert.Equal("(short)30000", Serialize((short)30000));
        Assert.Equal("(ushort)60000", Serialize((ushort)60000));
        Assert.Equal("42", Serialize(42));
        Assert.Equal("42u", Serialize(42u));
        Assert.Equal("42L", Serialize(42L));
        Assert.Equal("42UL", Serialize(42UL));
        Assert.Equal("1.5f", Serialize(1.5f));
        Assert.Equal("2.5d", Serialize(2.5d));
        Assert.Equal("1.5m", Serialize(1.5m));
        Assert.Equal("'x'", Serialize('x'));
        Assert.Equal("\"hello\"", Serialize("hello"));
        Assert.Equal("\"a\\\"b\"", Serialize("a\"b"));
    }

    [Fact(DisplayName = "Special floating-point values serialize to named constants")]
    public void Case2()
    {
        Assert.Equal("float.NaN", Serialize(float.NaN));
        Assert.Equal("float.PositiveInfinity", Serialize(float.PositiveInfinity));
        Assert.Equal("float.NegativeInfinity", Serialize(float.NegativeInfinity));
        Assert.Equal("double.NaN", Serialize(double.NaN));
        Assert.Equal("double.PositiveInfinity", Serialize(double.PositiveInfinity));
        Assert.Equal("double.NegativeInfinity", Serialize(double.NegativeInfinity));
    }

    [Fact(DisplayName = "Null serializes to null")]
    public void Case3()
    {
        Assert.Equal("null", Serialize(null));
    }

    [Fact(DisplayName = "Arrays serialize as typed array literals")]
    public void Case4()
    {
        Assert.Equal("new bool[] { true, false }", Serialize(new[] { true, false }));
        Assert.Equal("new byte[] { (byte)1 }", Serialize(new[] { (byte)1 }));
        Assert.Equal("new sbyte[] { (sbyte)-1 }", Serialize(new[] { (sbyte)-1 }));
        Assert.Equal("new short[] { (short)2 }", Serialize(new[] { (short)2 }));
        Assert.Equal("new ushort[] { (ushort)3 }", Serialize(new[] { (ushort)3 }));
        Assert.Equal("new int[] { 4 }", Serialize(new[] { 4 }));
        Assert.Equal("new uint[] { 5u }", Serialize(new[] { 5u }));
        Assert.Equal("new long[] { 6L }", Serialize(new[] { 6L }));
        Assert.Equal("new ulong[] { 7UL }", Serialize(new[] { 7UL }));
        Assert.Equal("new float[] { 1.5f }", Serialize(new[] { 1.5f }));
        Assert.Equal("new double[] { 2.5d }", Serialize(new[] { 2.5d }));
        Assert.Equal("new decimal[] { 3.5m }", Serialize(new[] { 3.5m }));
        Assert.Equal("new char[] { 'x' }", Serialize(new[] { 'x' }));
        Assert.Equal("new string[] { \"a\", \"b\" }", Serialize(new[] { "a", "b" }));
    }

    [Fact(DisplayName = "Empty and nested arrays serialize as empty and nested literals")]
    public void Case5()
    {
        Assert.Equal("new int[] {  }", Serialize(Array.Empty<int>()));
        Assert.Equal(
            "new int[][] { new int[] { 1 }, new int[] { 2, 3 } }",
            Serialize(new[] { new[] { 1 }, new[] { 2, 3 } })
        );
    }

    [Fact(DisplayName = "Lists serialize as typed List<K,V> literals")]
    public void Case6()
    {
        Assert.Equal(
            "new global::System.Collections.Generic.List<int> { 1, 2, 3 }",
            Serialize(new List<int> { 1, 2, 3 })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.List<string> {  }",
            Serialize(new List<string>())
        );
        Assert.Equal(
            "new global::System.Collections.Generic.List<global::System.Collections.Generic.List<int>> "
                + "{ new global::System.Collections.Generic.List<int> { 1 } }",
            Serialize(new List<List<int>> { new List<int> { 1 } })
        );
    }

    [Fact(DisplayName = "Dictionaries serialize as Dictionary<K,V> literals")]
    public void Case7()
    {
        // The comparer the author named rides in the literal: a well-known
        // static is named by instance identity.
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int>(global::System.StringComparer.Ordinal) { { \"a\", 1 }, { \"b\", 2 } }",
            Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int>(global::System.StringComparer.Ordinal) {  }",
            Serialize(new Dictionary<string, int>(StringComparer.Ordinal))
        );
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<int>>(global::System.StringComparer.Ordinal) { { \"a\", new global::System.Collections.Generic.List<int> { 1 } } }",
            Serialize(
                new Dictionary<string, List<int>>(StringComparer.Ordinal)
                {
                    ["a"] = new List<int> { 1 },
                }
            )
        );
    }

    [Fact(DisplayName = "Unsupported values fail with AUGUR008 instead of throwing")]
    public void Case8()
    {
        var unsupported = Failure(new object());
        Assert.Contains("object", unsupported.Message, StringComparison.Ordinal);

        var rankTwo = Failure(new int[2, 2]);
        Assert.Contains("rank 2", rankTwo.Message, StringComparison.Ordinal);

        var nested = Failure(new Payload(1));
        Assert.Contains("SerializerTests.Payload", nested.Message, StringComparison.Ordinal);

        // A default ImmutableArray has no backing array; the check refuses it
        // before enumeration rather than letting the throw escape unlocated.
        var defaultArray = Failure(default(ImmutableArray<int>));
        Assert.Contains("default ImmutableArray", defaultArray.Message, StringComparison.Ordinal);

        var defaultFrozen = Failure(default(ImmutableArray<int>), FrozenSurface.FrozenList);
        Assert.Contains("default ImmutableArray", defaultFrozen.Message, StringComparison.Ordinal);

        // A dictionary whose key and value types live on no generic
        // IDictionary is refused with a located failure, not a crash.
        var noTypes = Failure(new Hashtable { ["a"] = 1 }, FrozenSurface.FrozenDictionary);
        Assert.Contains("has no key and value types", noTypes.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "IsMutable flags arrays and every mutable collection shape")]
    public void Case9()
    {
        Assert.True(Serializer.IsMutable(typeof(int[])));
        Assert.True(Serializer.IsMutable(typeof(List<int>)));
        Assert.True(Serializer.IsMutable(typeof(IList<int>)));
        Assert.True(Serializer.IsMutable(typeof(IReadOnlyList<int>)));
        Assert.True(Serializer.IsMutable(typeof(IEnumerable<int>)));
        Assert.True(Serializer.IsMutable(typeof(ICollection<int>)));
        Assert.True(Serializer.IsMutable(typeof(IReadOnlyCollection<int>)));
        Assert.True(Serializer.IsMutable(typeof(Dictionary<string, int>)));
        Assert.True(Serializer.IsMutable(typeof(IDictionary<string, int>)));
        Assert.True(Serializer.IsMutable(typeof(IReadOnlyDictionary<string, int>)));

        // A frozen container holding a mutable value is not shared, or one
        // caller's mutation of an inner value reaches the next caller.
        Assert.True(Serializer.IsMutable(typeof(ImmutableArray<List<int>>)));
        Assert.True(Serializer.IsMutable(typeof(ImmutableList<List<string>>)));
        Assert.True(Serializer.IsMutable(typeof(ImmutableHashSet<List<int>>)));
        Assert.True(Serializer.IsMutable(typeof(ImmutableDictionary<string, List<int>>)));
    }

    [Fact(DisplayName = "IsMutable leaves primitives and other types immutable")]
    public void Case10()
    {
        Assert.False(Serializer.IsMutable(typeof(int)));
        Assert.False(Serializer.IsMutable(typeof(string)));
        Assert.False(Serializer.IsMutable(typeof(bool)));
        Assert.False(Serializer.IsMutable(typeof(object)));
        Assert.False(Serializer.IsMutable(typeof(HashSet<int>)));
        Assert.False(Serializer.IsMutable(typeof(int?)));
        Assert.False(Serializer.IsMutable(typeof(ImmutableArray<int>)));
        Assert.False(Serializer.IsMutable(typeof(ImmutableList<int>)));
        Assert.False(Serializer.IsMutable(typeof(ImmutableHashSet<int>)));
        Assert.False(Serializer.IsMutable(typeof(ImmutableDictionary<string, int>)));

        // A frozen container holding only frozen values is shared.
        Assert.False(Serializer.IsMutable(typeof(ImmutableArray<ImmutableArray<int>>)));
        Assert.False(Serializer.IsMutable(typeof(ImmutableDictionary<string, ImmutableList<int>>)));
    }

    [Fact(DisplayName = "CanSerialize accepts the supported type surface")]
    public void Case11()
    {
        Assert.True(Serializer.CanSerialize(typeof(bool)));
        Assert.True(Serializer.CanSerialize(typeof(byte)));
        Assert.True(Serializer.CanSerialize(typeof(sbyte)));
        Assert.True(Serializer.CanSerialize(typeof(short)));
        Assert.True(Serializer.CanSerialize(typeof(ushort)));
        Assert.True(Serializer.CanSerialize(typeof(int)));
        Assert.True(Serializer.CanSerialize(typeof(uint)));
        Assert.True(Serializer.CanSerialize(typeof(long)));
        Assert.True(Serializer.CanSerialize(typeof(ulong)));
        Assert.True(Serializer.CanSerialize(typeof(float)));
        Assert.True(Serializer.CanSerialize(typeof(double)));
        Assert.True(Serializer.CanSerialize(typeof(decimal)));
        Assert.True(Serializer.CanSerialize(typeof(char)));
        Assert.True(Serializer.CanSerialize(typeof(string)));
        Assert.True(Serializer.CanSerialize(typeof(int?)));
        Assert.True(Serializer.CanSerialize(typeof(char?)));
        Assert.True(Serializer.CanSerialize(typeof(DateTime)));
        Assert.True(Serializer.CanSerialize(typeof(TimeSpan)));
        Assert.True(Serializer.CanSerialize(typeof(DateTime?)));
        Assert.True(Serializer.CanSerialize(typeof(DateOnly)));
        Assert.True(Serializer.CanSerialize(typeof(TimeOnly)));
        Assert.True(Serializer.CanSerialize(typeof(DateTimeOffset)));
        Assert.True(Serializer.CanSerialize(typeof(List<DateTime>)));
        Assert.True(Serializer.CanSerialize(typeof(Dictionary<string, TimeSpan>)));
        Assert.True(Serializer.CanSerialize(typeof(List<DateOnly>)));
        Assert.True(Serializer.CanSerialize(typeof(int[])));
        Assert.True(Serializer.CanSerialize(typeof(string[])));
        Assert.True(Serializer.CanSerialize(typeof(List<int>)));
        Assert.True(Serializer.CanSerialize(typeof(IList<string>)));
        Assert.True(Serializer.CanSerialize(typeof(IReadOnlyList<double>)));
        Assert.True(Serializer.CanSerialize(typeof(IEnumerable<bool>)));
        Assert.True(Serializer.CanSerialize(typeof(ICollection<char>)));
        Assert.True(Serializer.CanSerialize(typeof(IReadOnlyCollection<decimal>)));
        Assert.True(Serializer.CanSerialize(typeof(List<List<int>>)));
        Assert.True(Serializer.CanSerialize(typeof(Dictionary<string, int>)));
        Assert.True(Serializer.CanSerialize(typeof(IDictionary<string, bool>)));
        Assert.True(Serializer.CanSerialize(typeof(IReadOnlyDictionary<char, double>)));
        Assert.True(Serializer.CanSerialize(typeof(Dictionary<string, List<int>>)));
        Assert.True(Serializer.CanSerialize(typeof(ImmutableArray<int>)));
        Assert.True(Serializer.CanSerialize(typeof(ImmutableList<string>)));
        Assert.True(Serializer.CanSerialize(typeof(ImmutableHashSet<double>)));
        Assert.True(Serializer.CanSerialize(typeof(ImmutableDictionary<char, float>)));
        Assert.True(Serializer.CanSerialize(typeof(List<ImmutableArray<int>>)));
        Assert.True(Serializer.CanSerialize(typeof(Guid)));
        Assert.True(Serializer.CanSerialize(typeof(Guid?)));
        Assert.True(Serializer.CanSerialize(typeof(IntPtr)));
        Assert.True(Serializer.CanSerialize(typeof(UIntPtr)));
        Assert.True(Serializer.CanSerialize(typeof(Half)));
        Assert.True(Serializer.CanSerialize(typeof(Int128)));
        Assert.True(Serializer.CanSerialize(typeof(UInt128)));
        Assert.True(Serializer.CanSerialize(typeof(BigInteger)));
        Assert.True(Serializer.CanSerialize(typeof(Version)));
        Assert.True(Serializer.CanSerialize(typeof(Rune)));
        Assert.True(Serializer.CanSerialize(typeof(List<Guid>)));
    }

    [Fact(DisplayName = "CanSerialize refuses rank-2 arrays and unsupported types")]
    public void Case12()
    {
        Assert.False(Serializer.CanSerialize(typeof(int[,])));
        Assert.False(Serializer.CanSerialize(typeof(object)));
        Assert.False(Serializer.CanSerialize(typeof(HashSet<int>)));
        Assert.False(Serializer.CanSerialize(typeof(ImmutableSortedSet<int>)));
    }

    [Fact(DisplayName = "A frozen list surface freezes a collection expression")]
    public void Case19()
    {
        // The declared surface wins over the runtime type: a List<int>, an
        // int[] and a string all freeze as a collection expression, and the
        // compiler selects the type from the declaration the method makes.
        Assert.Equal("[1, 2, 3]", Serialize(new List<int> { 1, 2, 3 }, FrozenSurface.FrozenList));
        Assert.Equal("[]", Serialize(new List<int>(), FrozenSurface.FrozenList));
        Assert.Equal("[1, 2]", Serialize(new[] { 1, 2 }, FrozenSurface.FrozenList));
        Assert.Equal("['a', 'b']", Serialize("ab", FrozenSurface.FrozenList));
        // A null element is written as null: the compiler converts the element
        // to the declared element type, without the overload ambiguity Create
        // has.
        Assert.Equal("[null]", Serialize(new List<string> { null }, FrozenSurface.FrozenList));
        Assert.Equal(
            "[\"a\", null]",
            Serialize(new List<string> { "a", null }, FrozenSurface.FrozenList)
        );
        // Nested elements serialize at the runtime surface, so an inner list
        // keeps the literal of its own type inside the collection expression.
        Assert.Equal(
            "[new global::System.Collections.Generic.List<int> { 1 }]",
            Serialize(new List<List<int>> { new List<int> { 1 } }, FrozenSurface.FrozenList)
        );
        Assert.Equal("null", Serialize(null, FrozenSurface.FrozenList));
    }

    [Fact(DisplayName = "A frozen dictionary surface freezes an ImmutableDictionary literal")]
    public void Case20()
    {
        // ImmutableDictionary has no public constructor, so the literal is a
        // chain of Add calls over the shared empty instance, and the empty
        // dictionary is the chain with no links. A comparer the author named
        // rides in the WithComparers segment.
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.WithComparers(global::System.StringComparer.Ordinal).Add(\"a\", 1).Add(\"b\", 2)",
            Serialize(
                new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 },
                FrozenSurface.FrozenDictionary
            )
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.WithComparers(global::System.StringComparer.Ordinal)",
            Serialize(
                new Dictionary<string, int>(StringComparer.Ordinal),
                FrozenSurface.FrozenDictionary
            )
        );

        // A non-generic type implementing IDictionary - a subclass of
        // Dictionary<K,V> - yields its key and value types through the
        // interface rather than crashing on empty generic arguments.
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.Add(\"a\", 1)",
            Serialize(new MyDict { ["a"] = 1 }, FrozenSurface.FrozenDictionary)
        );
        Assert.Equal("null", Serialize(null, FrozenSurface.FrozenDictionary));
    }

    [Fact(DisplayName = "A surface the value cannot honour fails with AUGUR008")]
    public void Case21()
    {
        // A dictionary does not enumerate as a list, and a list is not a
        // dictionary, so a mismatched surface is a serialization failure
        // rather than a wrong literal.
        var asList = Failure(
            new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 },
            FrozenSurface.FrozenList
        );
        Assert.Contains("Dictionary", asList.Message, StringComparison.Ordinal);

        var asDictionary = Failure(new List<int> { 1 }, FrozenSurface.FrozenDictionary);
        Assert.Contains("List", asDictionary.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Frozen collection values freeze as literals of their own type")]
    public void Case22()
    {
        // A weak declaration - a method declared as IEnumerable - lets the
        // runtime surface decide, so a frozen value keeps the literal of its
        // own type: a frozen list as a Create call, a frozen dictionary as a
        // chain of Add calls over the shared empty instance.
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableArray.Create<int>(1, 2)",
            Serialize(ImmutableArray.Create(1, 2))
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableArray.Create<string>()",
            Serialize(ImmutableArray.Create<string>())
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableList.Create<string>(\"a\")",
            Serialize(ImmutableList.Create("a"))
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableHashSet.Create<int>(3)",
            Serialize(ImmutableHashSet.Create(3))
        );
        // A null element is cast to the element type: a bare null is ambiguous
        // between Create<T>(T) and Create<T>(params T[]).
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableList.Create<string>((string)null)",
            Serialize(ImmutableList.Create<string>((string)null))
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.Add(\"a\", 1)",
            Serialize(ImmutableDictionary<string, int>.Empty.Add("a", 1))
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty",
            Serialize(ImmutableDictionary<string, int>.Empty)
        );

        // A frozen value nested in a list keeps its own type, so the element
        // type the outer literal declares accepts it.
        Assert.Equal(
            "new global::System.Collections.Generic.List<global::System.Collections.Immutable.ImmutableArray<int>> "
                + "{ global::System.Collections.Immutable.ImmutableArray.Create<int>(1, 2) }",
            Serialize(new List<ImmutableArray<int>> { ImmutableArray.Create(1, 2) })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.List<global::System.Collections.Immutable.ImmutableDictionary<string, int>> "
                + "{ global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.Add(\"a\", 1) }",
            Serialize(
                new List<ImmutableDictionary<string, int>>
                {
                    ImmutableDictionary<string, int>.Empty.Add("a", 1),
                }
            )
        );
    }

    // A nested type exercises the '+' to '.' rewrite the serializer applies to
    // type names, and a class whose only constructor takes a parameter no state
    // member can supply exercises the refusal: there is nothing to reproduce it
    // from.
    private sealed class Payload
    {
        public Payload(int tag) { }
    }

    // A non-generic dictionary: its key and value types live on the inherited
    // IDictionary<string, int>, not on the type itself.
    private sealed class MyDict : Dictionary<string, int> { }

    // The shapes the serializer freezes for structs: a record struct, a struct
    // with settable fields, a readonly-field struct with a matching
    // constructor, a simple class and a struct carrying an unsupportable field.
    private readonly record struct Point(int X, int Y);

    private struct Vec
    {
        public int X;
        public int Y;
    }

    private readonly struct Line
    {
        public readonly int From;
        public readonly int To;

        public Line(int from, int to)
        {
            From = from;
            To = to;
        }
    }

    private sealed class Person
    {
        public string Name = "";
        public int Age;
    }

    private struct BadBox
    {
        public int Ok;

        public object Handle;
    }

    // The shapes constructor-only classes freeze as: a record class, a class
    // whose constructor covers the head of its state, a class with a readonly
    // field the constructor reproduces, and a class no constructor can place.
    private record class Contact(string Name, string Email);

    private class Order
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

    private class Money
    {
        public readonly decimal Amount;
        public string Currency = "";

        public Money(decimal amount)
        {
            Amount = amount;
        }
    }

    private class Tag
    {
        public readonly int Id;

        public Tag(string label) { }
    }

    // A readonly member past the covered prefix: no literal can place it, and
    // a name-only match would emit an initializer the host cannot compile.
    private class Bad
    {
        public int Id;
        public readonly string Name = "";

        public Bad(int id)
        {
            Id = id;
        }
    }

    // A constructor whose parameter type does not match the member's: the name
    // matches, so only the type check keeps the literal compilable.
    private class Wrong
    {
        public int Id;

        public Wrong(string id) { }
    }

    // Two constructors take prefixes of different length; the longest wins.
    private class Longest
    {
        public int A;
        public int B;

        public Longest(int a)
        {
            A = a;
        }

        public Longest(int a, int b)
        {
            A = a;
            B = b;
        }
    }

    [Fact(DisplayName = "Enums serialize to their fully qualified member name")]
    public void Case13()
    {
        Assert.Equal("global::Augur.Tests.Weather.Sunny", Serialize(Weather.Sunny));
        Assert.Equal("global::Augur.Tests.Weather.Rainy", Serialize(Weather.Rainy));
    }

    [Fact(DisplayName = "Enum values with no member name serialize as a cast")]
    public void Case14()
    {
        // A cast to a number no member names, and a combination of flags, both
        // come back from Enum.GetName as null, so they are written as a cast of
        // the underlying value instead of being refused.
        Assert.Equal("(global::Augur.Tests.Weather)42", Serialize((Weather)42));
        Assert.Equal("(global::Augur.Tests.Access)3", Serialize(Access.Read | Access.Write));
        Assert.Equal("(global::Augur.Tests.Access)4", Serialize((Access)4));
    }

    [Fact(DisplayName = "Enum members with keyword names are written with the escape")]
    public void Case15()
    {
        Assert.Equal("global::Augur.Tests.Keywords.@class", Serialize(Keywords.@class));
    }

    [Fact(DisplayName = "Enums inside arrays and lists serialize element by element")]
    public void Case16()
    {
        Assert.Equal(
            "new global::Augur.Tests.Weather[] { global::Augur.Tests.Weather.Sunny, global::Augur.Tests.Weather.Rainy }",
            Serialize(new[] { Weather.Sunny, Weather.Rainy })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.List<global::Augur.Tests.Weather> { global::Augur.Tests.Weather.Sunny }",
            Serialize(new List<Weather> { Weather.Sunny })
        );
    }

    [Fact(DisplayName = "CanSerialize accepts enums, nullable enums and collections of them")]
    public void Case17()
    {
        Assert.True(Serializer.CanSerialize(typeof(Weather)));
        Assert.True(Serializer.CanSerialize(typeof(Weather?)));
        Assert.True(Serializer.CanSerialize(typeof(Weather[])));
        Assert.True(Serializer.CanSerialize(typeof(List<Weather>)));
        Assert.True(Serializer.CanSerialize(typeof(Dictionary<string, Access>)));
        Assert.False(Serializer.IsMutable(typeof(Weather)));
    }

    [Fact(DisplayName = "The date and time types serialize to exact constructor forms")]
    public void Case18()
    {
        var utc = new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Utc);
        Assert.Equal(
            "new global::System.DateTime(637134786450000000L, global::System.DateTimeKind.Utc)",
            Serialize(utc)
        );

        var local = new DateTime(2020, 1, 1, 12, 30, 45, DateTimeKind.Local);
        Assert.Equal(
            "new global::System.DateTime(637134786450000000L, global::System.DateTimeKind.Local)",
            Serialize(local)
        );

        // Sub-millisecond ticks survive: the ticks constructor is the only one
        // that keeps them, which is why every fractional digit round-trips.
        var precise = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddTicks(1234567);
        Assert.Equal(
            "new global::System.DateTime(637134336001234567L, global::System.DateTimeKind.Unspecified)",
            Serialize(precise)
        );

        Assert.Equal(
            "new global::System.TimeSpan(90000000000L)",
            Serialize(TimeSpan.FromHours(2.5))
        );
        Assert.Equal(
            "new global::System.TimeSpan(-864000000000L)",
            Serialize(TimeSpan.FromDays(-1))
        );
        Assert.Equal(
            "new global::System.TimeSpan(1234567L)",
            Serialize(TimeSpan.FromTicks(1234567))
        );

        // DateOnly is exact in its year, month and day form; TimeOnly and
        // DateTimeOffset ride the ticks constructors so sub-second precision and
        // the offset survive.
        Assert.Equal(
            "new global::System.DateOnly(2020, 1, 1)",
            Serialize(new DateOnly(2020, 1, 1))
        );
        Assert.Equal(
            "new global::System.TimeOnly(90000000000L)",
            Serialize(TimeOnly.FromTimeSpan(TimeSpan.FromHours(2.5)))
        );
        Assert.Equal(
            "new global::System.TimeOnly(1234567L)",
            Serialize(TimeOnly.FromTimeSpan(TimeSpan.FromTicks(1234567)))
        );
        Assert.Equal(
            "new global::System.DateTimeOffset(637134786450000000L, new global::System.TimeSpan(72000000000L))",
            Serialize(new DateTimeOffset(2020, 1, 1, 12, 30, 45, TimeSpan.FromHours(2)))
        );
    }

    [Fact(DisplayName = "Tuples serialize to tuple literals")]
    public void Case23()
    {
        Assert.Equal("(0, \"x\")", Serialize((0, "x")));
        Assert.Equal("((1, 2), (3, 4))", Serialize(((1, 2), (3, 4))));
        Assert.Equal("(1, 2, 3)", Serialize((1, 2, 3)));
    }

    [Fact(DisplayName = "A record struct serializes to a constructor expression")]
    public void Case24()
    {
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Point(1, 2)",
            Serialize(new Point(1, 2))
        );
    }

    [Fact(DisplayName = "Structs serialize to initializers or constructor expressions")]
    public void Case25()
    {
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Vec { X = 1, Y = 2 }",
            Serialize(new Vec { X = 1, Y = 2 })
        );

        // Readonly fields have no initializer form; the constructor reproduces them.
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Line(1, 2)",
            Serialize(new Line(1, 2))
        );
    }

    [Fact(DisplayName = "A simple class serializes to an object initializer")]
    public void Case26()
    {
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Person { Name = \"alice\", Age = 30 }",
            Serialize(new Person { Name = "alice", Age = 30 })
        );
    }

    [Fact(DisplayName = "An unsupportable field fails with the field named")]
    public void Case27()
    {
        // The value of the unsupportable member fails at render time and the
        // path names the member it sits in.
        var failure = Failure(new BadBox { Ok = 1, Handle = new HashSet<int>() });
        Assert.Contains("Handle", failure.Message, StringComparison.Ordinal);

        Assert.Null(Serializer.DescribeFailure(typeof(Point)));
        Assert.Equal(
            "Member 'Handle' of type 'object' has no literal form",
            Serializer.DescribeFailure(typeof(BadBox))
        );
    }

    [Fact(DisplayName = "CanSerialize and IsMutable cover tuples, structs and classes")]
    public void Case28()
    {
        Assert.True(Serializer.CanSerialize(typeof((int, string))));
        Assert.True(Serializer.CanSerialize(typeof(Point)));
        Assert.True(Serializer.CanSerialize(typeof(Vec)));
        Assert.True(Serializer.CanSerialize(typeof(Person)));
        Assert.True(Serializer.CanSerialize(typeof(List<Vec>)));
        Assert.True(Serializer.CanSerialize(typeof(List<(int, string)>)));
        Assert.False(Serializer.CanSerialize(typeof(BadBox)));

        // A mutable class, struct or tuple element is frozen per call site,
        // while readonly state is shared.
        Assert.True(Serializer.IsMutable(typeof(Person)));
        Assert.True(Serializer.IsMutable(typeof(Vec)));
        Assert.True(Serializer.IsMutable(typeof((int, List<int>))));
        Assert.False(Serializer.IsMutable(typeof(Point)));
        Assert.False(Serializer.IsMutable(typeof(Line)));
        Assert.False(Serializer.IsMutable(typeof((int, string))));
    }

    [Fact(DisplayName = "A record class serializes to a constructor expression")]
    public void Case29()
    {
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Contact(\"alice\", \"alice@example.com\")",
            Serialize(new Contact("alice", "alice@example.com"))
        );

        Assert.True(Serializer.CanSerialize(typeof(Contact)));
    }

    [Fact(
        DisplayName = "A constructor-only class serializes to a constructor call and an initializer"
    )]
    public void Case30()
    {
        // The constructor covers the head of the state; the initializer writes
        // the remaining settable member.
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Order(\"sku\", 2) { Note = \"\" }",
            Serialize(new Order("sku", 2) { Note = "" })
        );

        // A readonly field has no initializer form; the constructor reproduces
        // it and the initializer writes the rest.
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Money(1.5m) { Currency = \"USD\" }",
            Serialize(new Money(1.5m) { Currency = "USD" })
        );

        Assert.True(Serializer.CanSerialize(typeof(Order)));
        Assert.True(Serializer.CanSerialize(typeof(Money)));
        Assert.True(Serializer.IsMutable(typeof(Order)));
    }

    [Fact(DisplayName = "A class no constructor can reproduce fails with the member named")]
    public void Case31()
    {
        var failure = Failure(new Tag("x"));
        Assert.Contains("Id", failure.Message, StringComparison.Ordinal);

        Assert.False(Serializer.CanSerialize(typeof(Tag)));
        Assert.Equal(
            "Member 'Id' of type 'int' is not covered by any constructor",
            Serializer.DescribeFailure(typeof(Tag))
        );
    }

    [Fact(DisplayName = "A readonly member past the covered prefix fails with the member named")]
    public void Case32()
    {
        var failure = Failure(new Bad(1));
        Assert.Contains("Name", failure.Message, StringComparison.Ordinal);

        Assert.False(Serializer.CanSerialize(typeof(Bad)));
        Assert.Equal(
            "Member 'Name' of type 'string' is not covered by any constructor",
            Serializer.DescribeFailure(typeof(Bad))
        );
    }

    [Fact(DisplayName = "A constructor whose parameter type does not match is not a match")]
    public void Case33()
    {
        var failure = Failure(new Wrong("x"));
        Assert.Contains("Id", failure.Message, StringComparison.Ordinal);

        Assert.False(Serializer.CanSerialize(typeof(Wrong)));
        Assert.Equal(
            "Member 'Id' of type 'int' is not covered by any constructor",
            Serializer.DescribeFailure(typeof(Wrong))
        );
    }

    [Fact(DisplayName = "The longest matching constructor wins")]
    public void Case34()
    {
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Longest(1, 2)",
            Serialize(new Longest(1, 2))
        );
    }

    [Fact(DisplayName = "A well-known comparer is named in the literal")]
    public void Case35()
    {
        // The StringComparer statics are named by instance identity; the
        // default comparer is the one the literal uses anyway, so it stays
        // out and the literal keeps its existing form.
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int>(global::System.StringComparer.OrdinalIgnoreCase) { { \"on\", 1 } }",
            Serialize(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["on"] = 1 })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int> { { \"on\", 1 } }",
            Serialize(new Dictionary<string, int> { ["on"] = 1 })
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.WithComparers(global::System.StringComparer.OrdinalIgnoreCase).Add(\"on\", 1)",
            Serialize(
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["on"] = 1 },
                FrozenSurface.FrozenDictionary
            )
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableHashSet<string>.Empty.WithComparer(global::System.StringComparer.OrdinalIgnoreCase).Add(\"on\")",
            Serialize(
                ImmutableHashSet<string>
                    .Empty.WithComparer(StringComparer.OrdinalIgnoreCase)
                    .Add("on")
            )
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableHashSet<string>.Empty.WithComparer(global::System.StringComparer.OrdinalIgnoreCase)",
            Serialize(ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase))
        );

        // A value comparer has no one-comparer overload: the key is named as
        // EqualityComparer<T>.Default when it is the default but the value
        // comparer must still be written out.
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableDictionary<string, string>.Empty"
                + ".WithComparers(global::System.Collections.Generic.EqualityComparer<string>.Default, global::System.StringComparer.Ordinal)"
                + ".Add(\"a\", \"A\")",
            Serialize(
                ImmutableDictionary<string, string>
                    .Empty.WithComparers(EqualityComparer<string>.Default, StringComparer.Ordinal)
                    .Add("a", "A")
            )
        );
    }

    [Fact(DisplayName = "A custom comparer freezes through the value surface")]
    public void Case36()
    {
        // A comparer is a struct or class like any other: its state is the
        // literal's state, so it freezes through the same machinery - the
        // empty initializer for one with no state, an object initializer for
        // one with public settable state.
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int>(new global::Augur.Tests.SerializerTests.PrefixComparer()) { { \"apple\", 1 } }",
            Serialize(new Dictionary<string, int>(new PrefixComparer()) { ["apple"] = 1 })
        );
        Assert.Equal(
            "new global::System.Collections.Generic.Dictionary<string, int>(new global::Augur.Tests.SerializerTests.PrefixedComparer { Prefix = 3 }) { { \"apple\", 1 } }",
            Serialize(
                new Dictionary<string, int>(new PrefixedComparer { Prefix = 3 }) { ["apple"] = 1 }
            )
        );
        Assert.Equal(
            "global::System.Collections.Immutable.ImmutableHashSet<string>.Empty.WithComparer(new global::Augur.Tests.SerializerTests.PrefixComparer()).Add(\"apple\")",
            Serialize(
                ImmutableHashSet<string>.Empty.WithComparer(new PrefixComparer()).Add("apple")
            )
        );
    }

    [Fact(DisplayName = "A comparer that is neither named nor frozen is refused")]
    public void Case37()
    {
        // A private field is hidden state: no literal can reproduce the
        // comparer, so the dictionary that carries it is refused instead of
        // silently losing the comparison rule.
        var runtime = Failure(new Dictionary<string, int>(new OpaqueComparer(2)) { ["a"] = 1 });
        Assert.Contains("OpaqueComparer", runtime.Message, StringComparison.Ordinal);

        var frozen = Failure(
            new Dictionary<string, int>(new OpaqueComparer(2)) { ["a"] = 1 },
            FrozenSurface.FrozenDictionary
        );
        Assert.Contains("OpaqueComparer", frozen.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A parse contract value freezes as its parse literal")]
    public void Case38()
    {
        // The string form: the consumer parses the value's own text back.
        Assert.Equal(
            "global::System.Guid.Parse(\"2d0e1b78-4f6a-4b7c-9d3e-8f1a2b3c4d5e\")",
            Serialize(new Guid("2d0e1b78-4f6a-4b7c-9d3e-8f1a2b3c4d5e"))
        );
        Assert.Equal(
            "global::System.Guid.Parse(\"00000000-0000-0000-0000-000000000000\")",
            Serialize(Guid.Empty)
        );
        Assert.Equal("global::System.IntPtr.Parse(\"42\")", Serialize(new IntPtr(42)));
        Assert.Equal(
            "global::System.Int128.Parse(\"-170141183460469231731687303715884105728\")",
            Serialize(Int128.MinValue)
        );
        Assert.Equal("global::System.Half.Parse(\"1.5\")", Serialize((Half)1.5));
        // Version carries no IParsable, but its static Parse(string) is the
        // literal form the byte contract would otherwise reach for.
        Assert.Equal("global::System.Version.Parse(\"1.2.3\")", Serialize(Version.Parse("1.2.3")));

        // The byte form: the generated helper parses the UTF-8 bytes of the
        // value's text, because Rune's only parse path is the contract's bytes.
        Assert.Equal("AugurParseUtf8<global::System.Text.Rune>(\"x\")", Serialize(new Rune('x')));
        Assert.Equal(
            "AugurParseUtf8<global::System.Text.Rune>(\"\U0001F600\")",
            Serialize(new Rune(0x1F600))
        );
        Assert.Equal("AugurParseUtf8<global::System.Text.Rune>(\"\\0\")", Serialize(new Rune(0)));
    }

    [Fact(DisplayName = "A value that does not round-trip is refused")]
    public void Case39()
    {
        // NFloat's Parse reads the current culture's infinity symbol, so the
        // probe's outcome is culture-dependent: under en-US the invariant text
        // "Infinity" names no value, under the invariant culture it does. Pin
        // en-US so the refusal is deterministic on any machine - CI runs the
        // invariant culture, where the same text would parse.
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            // NFloat infinity names no value Parse can rebuild: the probe refuses
            // it instead of writing a literal that mis-renders.
            var infinity = Failure(NFloat.PositiveInfinity);
            Assert.Contains(
                "does not round-trip through Parse",
                infinity.Message,
                StringComparison.Ordinal
            );
            Assert.Contains("NFloat", infinity.Message, StringComparison.Ordinal);

            // A Parse that succeeds but rebuilds a different value fails the same
            // probe: the literal has to reproduce the frozen value, not merely
            // parse.
            var lossy = Failure(new Lossy(42));
            Assert.Contains(
                "does not round-trip through Parse",
                lossy.Message,
                StringComparison.Ordinal
            );
            Assert.Contains("Lossy", lossy.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact(
        DisplayName = "A parse contract type with no Parse(string) freezes through its TryParse shape"
    )]
    public void Case40()
    {
        // The contract's TryParse form is an instance of the well-known shape
        // family, so the contract alone names the literal: the consumer parses
        // the value's own text back through the helper the receiver carries.
        Assert.Equal(
            "AugurParse_Augur_Tests_SerializerTests_NoParse(\"Augur.Tests.SerializerTests+NoParse\")",
            Serialize(new NoParse())
        );
    }

    [Fact(
        DisplayName = "A struct with a parse contract member freezes through the member's literal"
    )]
    public void Case41()
    {
        // The member that used to be the canonical refusal now freezes
        // through its own literal form, and the struct carries it like any
        // other serializable state.
        Assert.Equal(
            "new global::Augur.Tests.SerializerTests.Tagged { Id = 1, Handle = global::System.Guid.Parse(\"00000000-0000-0000-0000-000000000000\") }",
            Serialize(new Tagged { Id = 1, Handle = Guid.Empty })
        );

        Assert.True(Serializer.CanSerialize(typeof(Tagged)));
    }

    [Fact(DisplayName = "A well-known duck-typed shape freezes through its literal forms")]
    public void Case42()
    {
        // The string form: a static Parse(string) with no interface in sight.
        Assert.Equal(
            "global::Augur.Tests.SerializerTests.Signed.Parse(\"42\")",
            Serialize(new Signed { Value = 42 })
        );

        // The plain TryParse form: the value's own text, rebuilt by the
        // per-type helper the receiver's generated part carries.
        Assert.Equal(
            "AugurParse_Augur_Tests_SerializerTests_Port(\"8080\")",
            Serialize(new Port { Number = 8080 })
        );

        // The IParsable form: the contract is one instance of the shape
        // family, so it freezes through the same helper machinery.
        Assert.Equal(
            "AugurParse_Augur_Tests_SerializerTests_PortP(\"80\")",
            Serialize(new PortP { Number = 80 })
        );

        Assert.True(Serializer.CanSerialize(typeof(Signed)));
        Assert.True(Serializer.CanSerialize(typeof(Port)));
        Assert.True(Serializer.CanSerialize(typeof(PortP)));
    }

    [Fact(DisplayName = "A shape whose candidates disagree is refused, naming them")]
    public void Case43()
    {
        // Parse rebuilds the value plus one while TryParse rebuilds it
        // exactly: the precedence winner fails while another candidate
        // succeeds, so the shape is ambiguous rather than silently picked.
        var failure = Failure(new Split { Value = 42 });
        Assert.Contains("is ambiguous", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Parse(string)", failure.Message, StringComparison.Ordinal);
        Assert.Contains("TryParse(string, out T)", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A failing shape is refused, naming its candidates")]
    public void Case44()
    {
        // The only candidate refuses the value's own text: the failure names
        // the candidate rather than mis-rendering the literal.
        var failure = Failure(new Refuse { Value = 42 });
        Assert.Contains(
            "does not round-trip through TryParse(string, out T)",
            failure.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Refuse", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A Parse that rebuilds another type is not a shape member")]
    public void Case45()
    {
        // The probe settled the exclusion: a static Parse(string) returning
        // another type is not a shape member, because the literal it would
        // render does not compile. The struct keeps its state surface.
        Assert.Equal("new global::Augur.Tests.SerializerTests.Stray()", Serialize(new Stray()));
    }

    // A comparer with no state: it freezes as the empty initializer form.
    private sealed class PrefixComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

        public int GetHashCode(string obj) => obj.GetHashCode();
    }

    // A comparer with public settable state: it freezes through an object
    // initializer, exactly like any other class.
    private sealed class PrefixedComparer : IEqualityComparer<string>
    {
        public int Prefix { get; set; }

        public bool Equals(string? x, string? y) =>
            string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(string obj) => obj.GetHashCode();
    }

    // A comparer whose state is private: hidden state no literal can
    // reproduce, so the collection that carries it is refused.
    private sealed class OpaqueComparer : IEqualityComparer<string>
    {
        private readonly int _factor;

        public OpaqueComparer(int factor)
        {
            _factor = factor;
        }

        public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

        public int GetHashCode(string obj) => obj.GetHashCode();
    }

    // A struct whose member is a parse contract type: the member freezes
    // through its own literal form.
    private struct Tagged
    {
        public int Id;

        public Guid Handle;
    }

    // A user struct with the well-known TryParse shape and no interface at
    // all: the duck-typed path needs no commitment to a BCL interface.
    private struct Port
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

    // A user struct with the IParsable form of the shape and no Parse(string):
    // #54's contract is one instance of the family, so it freezes through the
    // same helper.
    private struct PortP : IParsable<PortP>
    {
        public int Number;

        public override string ToString() => Number.ToString();

        public static PortP Parse(string text, IFormatProvider provider) =>
            new PortP { Number = int.Parse(text) };

        public static bool TryParse(string? text, IFormatProvider provider, out PortP result)
        {
            if (int.TryParse(text, out var number))
            {
                result = new PortP { Number = number };
                return true;
            }

            result = default;
            return false;
        }
    }

    // A user struct whose Parse(string) rebuilds the type: the string form of
    // the shape, with no interface in sight.
    private struct Signed
    {
        public int Value;

        public override string ToString() => Value.ToString();

        public static Signed Parse(string text) => new Signed { Value = int.Parse(text) };
    }

    // A shape whose candidates disagree about the same text: Parse rebuilds
    // the value plus one while TryParse rebuilds it exactly, so the shape is
    // ambiguous and refused.
    private struct Split
    {
        public int Value;

        public override string ToString() => Value.ToString();

        public static Split Parse(string text) => new Split { Value = int.Parse(text) + 1 };

        public static bool TryParse(string text, out Split result)
        {
            result = new Split { Value = int.Parse(text) };
            return true;
        }
    }

    // A shape whose only candidate refuses the value's own text: a failing
    // shape, refused with the candidates named.
    private struct Refuse
    {
        public int Value;

        public override string ToString() => Value.ToString();

        public static bool TryParse(string text, out Refuse result)
        {
            result = new Refuse { Value = int.Parse(text) };
            return false;
        }
    }

    // A static Parse(string) that rebuilds another type: not a shape member,
    // so the struct falls back to its state surface.
    private struct Stray
    {
        public static Port Parse(string text) => new Port { Number = int.Parse(text) };
    }

    // A parse contract type with no static Parse(string): its TryParse form
    // is an instance of the well-known shape family, so the contract alone is
    // enough to name the literal.
    private readonly struct NoParse : IParsable<NoParse>
    {
        public static NoParse Parse(string s, IFormatProvider provider) => default;

        public static bool TryParse(string? s, IFormatProvider provider, out NoParse result)
        {
            result = default;
            return true;
        }
    }

    // A parse contract type whose Parse rebuilds a different value: the probe
    // compares the parsed value with the frozen one, so the literal is refused
    // instead of silently changing the value.
    private readonly struct Lossy : IParsable<Lossy>
    {
        internal Lossy(int value)
        {
            Value = value;
        }

        public int Value { get; }

        public static Lossy Parse(string s) => new Lossy(0);

        public static Lossy Parse(string s, IFormatProvider provider) => new Lossy(0);

        public static bool TryParse(string? s, IFormatProvider provider, out Lossy result)
        {
            result = new Lossy(0);
            return true;
        }

        public override string ToString() => Value.ToString();
    }
}

public enum Weather
{
    Sunny,
    Rainy,
}

[Flags]
public enum Access
{
    None = 0,
    Read = 1,
    Write = 2,
}

public enum Keywords
{
    @class,
}
