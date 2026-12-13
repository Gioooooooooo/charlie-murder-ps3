// Branches, loops, switch tables, string switch (hash-based in release builds), goto,
// recursion, local functions, conditional operators, short-circuit logic.
using System;

class Program
{
    static int Fib(int n) { return n < 2 ? n : Fib(n - 1) + Fib(n - 2); }

    static string Classify(int n)
    {
        switch (n)
        {
            case 0: return "zero";
            case 1: return "one";
            case 2: return "two";
            case 3: case 4: return "few";
            case 10: return "ten";
            case 100: return "hundred";
            case -1: return "minus one";
            default: return n < 0 ? "negative" : "many";
        }
    }

    static int Keyword(string s)
    {
        switch (s)
        {
            case "alpha": return 1;
            case "beta": return 2;
            case "gamma": return 3;
            case "delta": return 4;
            case "epsilon": return 5;
            case "zeta": return 6;
            case "eta": return 7;
            case "theta": return 8;
            case "": return 9;
            case null: return -2;
            default: return -1;
        }
    }

    static char Grade(int score)
    {
        if (score >= 90) return 'A';
        else if (score >= 80) return 'B';
        else if (score >= 70) return 'C';
        return 'F';
    }

    static bool Side(string tag, bool v) { Console.Write(tag); return v; }

    static void Main()
    {
        for (int i = 0; i < 12; i++) Console.Write(Fib(i) + " ");
        Console.WriteLine();
        int[] probes = { 0, 1, 2, 3, 4, 5, 10, 100, -1, -7, 1000 };
        foreach (int p in probes) Console.WriteLine(p + " -> " + Classify(p));
        string[] words = { "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "", null, "Alpha" };
        foreach (string w in words) Console.WriteLine((w ?? "<null>") + " => " + Keyword(w));
        Console.WriteLine("" + Grade(95) + Grade(85) + Grade(75) + Grade(5));

        // nested loops with break / continue / labeled-style goto
        int found = -1;
        for (int i = 0; i < 10 && found < 0; i++)
        {
            for (int j = 0; j < 10; j++)
            {
                if (j == 3) continue;
                if (i * j == 42) { found = i * 100 + j; break; }
            }
        }
        Console.WriteLine("found " + found);
        int n = 0;
    again:
        n++;
        if (n < 5) goto again;
        Console.WriteLine("goto loop " + n);

        int k = 0, sum = 0;
        while (true) { k++; if (k % 2 == 0) continue; if (k > 15) break; sum += k; }
        Console.WriteLine("while " + sum);
        do { sum -= 7; } while (sum > 0);
        Console.WriteLine("do " + sum);

        // short-circuit evaluation order
        bool r1 = Side("a", false) && Side("b", true);
        bool r2 = Side("c", true) || Side("d", true);
        bool r3 = Side("e", true) & Side("f", false);
        bool r4 = Side("g", false) | Side("h", true);
        Console.WriteLine(" " + r1 + r2 + r3 + r4);
        bool t = true, f = false;
        Console.WriteLine(t ^ f); Console.WriteLine(!t); Console.WriteLine(t == f);

        int local = 10;
        int Twice(int v) { return v * 2 + local; }
        Console.WriteLine(Twice(5));
        static int Sq(int v) => v * v;
        Console.WriteLine(Sq(9));

        // switch on char and long
        foreach (char c in "a1-Z ")
        {
            switch (c)
            {
                case >= 'a' and <= 'z': Console.Write("lower "); break;
                case >= 'A' and <= 'Z': Console.Write("upper "); break;
                case >= '0' and <= '9': Console.Write("digit "); break;
                case ' ': Console.Write("space "); break;
                default: Console.Write("other "); break;
            }
        }
        Console.WriteLine();
        long big = 5000000000L;
        switch (big) { case 5000000000L: Console.WriteLine("big five"); break; default: Console.WriteLine("??"); break; }

        // conditional expressions with mixed types
        int z = 3;
        object o = z > 2 ? (object)"str" : (object)z;
        Console.WriteLine(o);
        Console.WriteLine(z > 2 ? 1.5 : 2);
        int? nz = z > 5 ? z : (int?)null;
        Console.WriteLine(nz.HasValue);
    }
}
