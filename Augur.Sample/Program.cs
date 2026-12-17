using System;
using System.Collections.Generic;
using Augur;

namespace Augur.Sample;

public static class Answers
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
}

public static class Program
{
    public static void Main()
    {
        Console.WriteLine(Answers.Banner("Augur"));
        Console.WriteLine("primes below 20: " + string.Join(", ", Answers.PrimesBelow(20)));
        Console.WriteLine("2 + 3 = " + Answers.Add(2, 3));
    }
}
