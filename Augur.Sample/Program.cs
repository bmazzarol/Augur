using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Augur;

namespace Augur.Sample;

public static partial class Answers
{
    [CompileTime]
    public static int Add(int a, int b) => a + b;

    [CompileTime]
    public static IReadOnlyList<int> PrimesBelow(int limit)
    {
        var primes = new List<int>();
        for (var candidate = 2; candidate < limit; candidate++)
        {
            var isPrime = true;
            for (var factor = 2; factor * factor <= candidate; factor++)
            {
                if (candidate % factor == 0)
                {
                    isPrime = false;
                    break;
                }
            }

            if (isPrime)
            {
                primes.Add(candidate);
            }
        }

        return primes;
    }

    [CompileTime]
    public static string Banner(string title)
    {
        var rule = new string('=', title.Length + 4);
        return rule + "\n= " + title + " =\n" + rule;
    }

    // A read-only declaration freezes an immutable literal: the caller gets an
    // ImmutableDictionary, not the Dictionary the body built, so no caller can
    // rewrite the recipe for the next one.
    [CompileTime]
    public static IReadOnlyDictionary<string, int> Portions() =>
        new Dictionary<string, int>(StringComparer.Ordinal) { ["flour"] = 500, ["salt"] = 10 };

    // A declared frozen collection type freezes as itself: the caller gets
    // the ImmutableArray the declaration promises.
    [CompileTime]
    public static ImmutableArray<int> FrozenPrimes() => ImmutableArray.Create(2, 3, 5, 7);

    // A domain turns the method into a table. Every value from 0 to 12 is
    // computed in the compiler, and the interceptor indexes that table, so a
    // call with a runtime argument is still a lookup.
    [CompileTime(0, 12)]
    public static int Triangle(int n) => n * (n + 1) / 2;

    // The bounds do not have to be literals. MaxIndent is a const, and Augur
    // reads it from the semantic model.
    private const int MaxIndent = 4;

    [CompileTime(min: 0, max: MaxIndent)]
    public static string Indent(int n) => new string(' ', n);

    // A result that can be modified cannot live in a shared static table, so
    // this domain is emitted as a switch and each call builds its own array.
    [CompileTime(1, 4)]
    public static char[] Rule(int width) => new char[width];
}

public static class Program
{
    public static void Main(string[] args)
    {
        Console.WriteLine(Answers.Banner("Augur"));
        Console.WriteLine("primes below 20: " + string.Join(", ", Answers.PrimesBelow(20)));
        Console.WriteLine("2 + 3 = " + Answers.Add(2, 3));
        Console.WriteLine(
            "portions = "
                + string.Join(
                    ", ",
                    Answers.Portions().Select(entry => entry.Key + " " + entry.Value)
                )
        );
        Console.WriteLine("frozen primes = " + string.Join(", ", Answers.FrozenPrimes()));

        // rows is not known to the compiler, so Triangle answers it from the
        // table the domain generated.
        int rows = args.Length == 0 ? 7 : args.Length;
        Console.WriteLine("triangle of " + rows + " = " + Answers.Triangle(rows));
        Console.WriteLine("triangle of 13 = " + Answers.Triangle(13));
        Console.WriteLine("indent of 3 = \"" + Answers.Indent(3) + "\"");
        Console.WriteLine("rule of 6 = " + new string(Answers.Rule(6)));
    }
}
