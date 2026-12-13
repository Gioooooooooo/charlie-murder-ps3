// Arrays: every element type, static initializer data (RuntimeHelpers.InitializeArray),
// jagged arrays, bounds checks, covariance + ArrayTypeMismatchException, Array.Copy/Clear/
// IndexOf/Resize/Reverse/Sort, multi-dimensional int[,] (Get/Set/Address accessors).
using System;

class Animal { public virtual string Name { get { return "animal"; } } }
class Dog : Animal { public override string Name { get { return "dog"; } } }

class Program
{
    static readonly int[] Primes = { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43, 47 };
    static readonly double[] Weights = { 0.5, -1.25, 3e10, double.MaxValue };
    static readonly byte[] Bytes = { 0, 1, 127, 128, 255, 42, 7, 9 };
    static readonly long[] Longs = { long.MinValue, -1, 0, 1, long.MaxValue };
    static readonly char[] Chars = { 'h', 'e', 'l', 'l', 'o' };
    static readonly short[] Shorts = { -32768, -1, 0, 32767 };
    static readonly float[] Floats = { 1.5f, -0.25f, 1e-30f };

    static int Sum(int[] a) { int s = 0; foreach (int x in a) s += x; return s; }

    static void Main()
    {
        Console.WriteLine(Primes.Length + " " + Sum(Primes) + " " + Primes[14]);
        foreach (var w in Weights) Console.Write(w + " ");
        Console.WriteLine();
        int bs = 0; foreach (var b in Bytes) bs += b; Console.WriteLine(bs);
        foreach (var l in Longs) Console.Write(l + " ");
        Console.WriteLine();
        Console.WriteLine(new string(Chars) + " " + Shorts[0] + " " + Shorts[3] + " " + Floats[2]);

        var sb = new sbyte[] { -128, 127 }; var us = new ushort[] { 65535, 1 }; var ui = new uint[] { 4000000000u }; var ul = new ulong[] { ulong.MaxValue };
        Console.WriteLine(sb[0] + " " + sb[1] + " " + us[0] + " " + ui[0] + " " + ul[0]);
        var bools = new bool[3]; bools[1] = true;
        Console.WriteLine(bools[0] + " " + bools[1] + " " + bools.Length);

        int[][] jag = new int[4][];
        for (int i = 0; i < jag.Length; i++) { jag[i] = new int[i + 1]; for (int j = 0; j <= i; j++) jag[i][j] = i * 10 + j; }
        foreach (var row in jag) Console.Write(string.Join(",", row) + " | ");
        Console.WriteLine();

        try { Console.WriteLine(Primes[15]); } catch (IndexOutOfRangeException e) { Console.WriteLine(e.Message); }
        try { Console.WriteLine(Primes[-1]); } catch (IndexOutOfRangeException) { Console.WriteLine("negative index"); }
        int minusOne = -1;
        try { var neg = new int[minusOne]; Console.WriteLine(neg.Length); } catch (OverflowException) { Console.WriteLine("negative size -> OverflowException"); }
        int[] nullArr = null;
        try { Console.WriteLine(nullArr.Length); } catch (NullReferenceException) { Console.WriteLine("null array"); }

        Animal[] animals = new Dog[2];
        animals[0] = new Dog();
        try { animals[1] = new Animal(); } catch (ArrayTypeMismatchException e) { Console.WriteLine("covariance: " + e.Message); }
        object[] objs = new string[] { "a", "b" };
        try { objs[0] = 1; } catch (ArrayTypeMismatchException) { Console.WriteLine("string[] as object[] rejects int"); }
        objs[1] = "ok";
        Console.WriteLine(animals[0].Name + " " + objs[1] + " " + (animals is Dog[]) + " " + (objs is string[]) + " " + (objs is object[]));

        int[] copy = new int[20];
        Array.Copy(Primes, 2, copy, 5, 10);
        Console.WriteLine(string.Join(" ", copy));
        Array.Copy(copy, 5, copy, 6, 10);
        Console.WriteLine(string.Join(" ", copy));
        Array.Clear(copy, 0, 8);
        Console.WriteLine(string.Join(" ", copy) + " idx " + Array.IndexOf(copy, 13) + " " + Array.IndexOf(copy, 1000));
        Array.Resize(ref copy, 4);
        Console.WriteLine(copy.Length + " " + copy[3]);
        string[] names = { "pear", "apple", "fig", "banana", "cherry" };
        Array.Sort(names, (x, y) => string.CompareOrdinal(x, y));
        Console.WriteLine(string.Join(",", names));
        int[] nums = { 5, 3, 9, -1, 0, 12, 7, 3 };
        Array.Sort(nums);
        Array.Reverse(nums);
        Console.WriteLine(string.Join(",", nums));

        int[,] grid = new int[3, 4];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) grid[i, j] = i * 4 + j;
        grid[1, 2] += 100;
        int gs = 0; for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) gs += grid[i, j];
        Console.WriteLine(gs + " " + grid[1, 2] + " " + grid.Length + " " + grid.GetLength(0) + " " + grid.GetLength(1));
        try { grid[3, 0] = 1; } catch (IndexOutOfRangeException) { Console.WriteLine("2D bounds"); }
        string[,] sgrid = new string[2, 2];
        sgrid[1, 1] = "x" + 1;
        GC.Collect();
        Console.WriteLine(sgrid[1, 1] + " " + (sgrid[0, 0] == null));

        long[] big = new long[100000];
        for (int i = 0; i < big.Length; i++) big[i] = (long)i * i;
        long tot = 0; for (int i = 0; i < big.Length; i += 1000) tot += big[i];
        Console.WriteLine(tot);
    }
}
