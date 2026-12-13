// Iterators (yield return state machines): IEnumerable<T>/IEnumerator<T>, nested
// iteration, try/finally inside iterators with early break (Dispose), custom
// IEnumerable implementations, non-generic IEnumerable, foreach over interfaces.
using System;
using System.Collections;
using System.Collections.Generic;

class Range : IEnumerable<int>
{
    int from, to;
    public Range(int f, int t) { from = f; to = t; }
    public IEnumerator<int> GetEnumerator() { for (int i = from; i < to; i++) yield return i; }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
}

class Program
{
    static IEnumerable<int> Fib(int n)
    {
        int a = 0, b = 1;
        for (int i = 0; i < n; i++) { yield return a; int t = a + b; a = b; b = t; }
    }

    static IEnumerable<string> WithCleanup(string tag)
    {
        Console.Write("[enter " + tag + "]");
        try
        {
            yield return tag + "1";
            yield return tag + "2";
            yield return tag + "3";
        }
        finally { Console.Write("[cleanup " + tag + "]"); }
    }

    static IEnumerable<T> Where<T>(IEnumerable<T> src, Func<T, bool> pred) { foreach (var x in src) if (pred(x)) yield return x; }
    static IEnumerable<U> Select<T, U>(IEnumerable<T> src, Func<T, U> f) { foreach (var x in src) yield return f(x); }
    static IEnumerable<int> Empty() { yield break; }
    static IEnumerable Untyped() { yield return 1; yield return "two"; yield return 3.0; }

    static void Main()
    {
        foreach (var f in Fib(15)) Console.Write(f + " ");
        Console.WriteLine();
        foreach (var s in WithCleanup("a")) Console.Write(s + " ");
        Console.WriteLine();
        foreach (var s in WithCleanup("b")) { Console.Write(s + " "); if (s == "b2") break; }
        Console.WriteLine();
        int sum = 0;
        foreach (var x in new Range(1, 101)) sum += x;
        Console.WriteLine(sum);
        foreach (var s in Select(Where(Fib(20), v => v % 2 == 0), v => "<" + v + ">")) Console.Write(s);
        Console.WriteLine();
        Console.WriteLine(new List<int>(Empty()).Count + " " + new List<int>(new Range(0, 5)).Count);
        foreach (object o in Untyped()) Console.Write(o + ";");
        Console.WriteLine();
        var e = Fib(5).GetEnumerator();
        while (e.MoveNext()) Console.Write(e.Current + ",");
        e.Dispose();
        Console.WriteLine();
        var en = Fib(3);
        int c1 = 0, c2 = 0;
        foreach (var v in en) c1++;
        foreach (var v in en) c2++;
        Console.WriteLine(c1 + " " + c2);
        IEnumerable<char> chars = "xyz";
        foreach (var ch in chars) Console.Write(ch);
        Console.WriteLine();
        try
        {
            foreach (var s in WithCleanup("c")) { if (s == "c2") throw new Exception("boom in loop"); }
        }
        catch (Exception ex) { Console.WriteLine(" caught " + ex.Message); }
    }
}
