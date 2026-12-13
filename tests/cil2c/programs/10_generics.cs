// Generics: generic classes/structs/methods, constraints and constrained. calls on value
// and reference type arguments, static fields per instantiation, generic interfaces,
// default(T), nested generic types, generic methods on generic types.
using System;
using System.Collections.Generic;

interface IShape { double Area(); string Name { get; } }
struct Sq : IShape { public double S; public double Area() { return S * S; } public string Name { get { return "sq"; } } }
class Circ : IShape { public double R; public double Area() { return 3 * R * R; } public string Name { get { return "circ"; } } }

class Box<T>
{
    public static int Instances;
    public T Value;
    public Box(T v) { Value = v; Instances++; }
    public U Map<U>(Func<T, U> f) { return f(Value); }
    public override string ToString() { return "Box(" + (Value == null ? "null" : Value.ToString()) + ")"; }
}

struct Pair<A, B>
{
    public A First; public B Second;
    public Pair(A a, B b) { First = a; Second = b; }
    public Pair<B, A> Swap() { return new Pair<B, A>(Second, First); }
    public override string ToString() { return "<" + First + "," + Second + ">"; }
}

class Node<T> where T : IComparable<T>
{
    public T Value; public Node<T> Left, Right;
    public Node(T v) { Value = v; }
    public void Insert(T v)
    {
        if (v.CompareTo(Value) < 0) { if (Left == null) Left = new Node<T>(v); else Left.Insert(v); }
        else { if (Right == null) Right = new Node<T>(v); else Right.Insert(v); }
    }
    public void Walk(List<T> output) { if (Left != null) Left.Walk(output); output.Add(Value); if (Right != null) Right.Walk(output); }
}

static class Util
{
    public static void Swap<T>(ref T a, ref T b) { T t = a; a = b; b = t; }
    public static T Max<T>(T a, T b) where T : IComparable<T> { return a.CompareTo(b) >= 0 ? a : b; }
    public static double TotalArea<T>(T[] shapes) where T : IShape { double s = 0; foreach (var x in shapes) s += x.Area(); return s; }
    public static string Names<T>(T[] shapes) where T : IShape { string r = ""; foreach (var x in shapes) r += x.Name; return r; }
    public static T First<T>(IEnumerable<T> e) { foreach (var x in e) return x; return default(T); }
    public static string Describe<T>(T v) { return typeName<T>() + ":" + (v == null ? "null" : v.ToString()); }
    static string typeName<T>() { return default(T) == null ? "ref" : "val"; }
    public static int CountWhere<T>(List<T> list, Predicate<T> p) { int n = 0; foreach (var x in list) if (p(x)) n++; return n; }
    public static T[] Fill<T>(int n, T v) { var a = new T[n]; for (int i = 0; i < n; i++) a[i] = v; return a; }
    public static bool Same<T>(T a, T b) { return EqualityComparer<T>.Default.Equals(a, b); }
    public static T Create<T>() where T : new() { return new T(); }
}

class Widget { public int Id = 77; public override string ToString() { return "widget" + Id; } }

class Program
{
    static void Main()
    {
        var bi = new Box<int>(5); var bs = new Box<string>("s"); var bs2 = new Box<string>(null); new Box<int>(6);
        Console.WriteLine(bi + " " + bs + " " + bs2 + " " + Box<int>.Instances + " " + Box<string>.Instances + " " + Box<double>.Instances);
        Console.WriteLine(bi.Map(x => x * 2.5) + " " + bs.Map(x => x + "!") + " " + bi.Map<string>(x => "#" + x));
        var p = new Pair<int, string>(1, "one");
        Console.WriteLine(p + " " + p.Swap() + " " + new Pair<Pair<int, string>, double>(p, 0.5));
        int x1 = 1, x2 = 2; Util.Swap(ref x1, ref x2);
        string s1 = "a", s2 = "b"; Util.Swap(ref s1, ref s2);
        Console.WriteLine(x1 + " " + x2 + " " + s1 + " " + s2);
        Console.WriteLine(Util.Max(3, 9) + " " + Util.Max("pear", "apple") + " " + Util.Max(2.5, -1.0));
        var sqs = new[] { new Sq { S = 2 }, new Sq { S = 3 } };
        var cs = new[] { new Circ { R = 1 }, new Circ { R = 2 } };
        IShape[] mixed = { new Sq { S = 1 }, new Circ { R = 1 } };
        Console.WriteLine(Util.TotalArea(sqs) + " " + Util.TotalArea(cs) + " " + Util.TotalArea(mixed) + " " + Util.Names(sqs) + Util.Names(mixed));
        var root = new Node<int>(50);
        foreach (int v in new[] { 30, 70, 20, 40, 60, 80, 35 }) root.Insert(v);
        var sorted = new List<int>(); root.Walk(sorted);
        Console.WriteLine(string.Join(",", sorted));
        var sroot = new Node<string>("m");
        foreach (var v in new[] { "c", "x", "a", "q" }) sroot.Insert(v);
        var ss = new List<string>(); sroot.Walk(ss);
        Console.WriteLine(string.Join(",", ss));
        Console.WriteLine(Util.First(new List<string> { "first", "second" }) + " " + Util.First(new int[0]) + " " + Util.First(new[] { 4.5 }));
        Console.WriteLine(Util.Describe(5) + " " + Util.Describe("str") + " " + Util.Describe<string>(null) + " " + Util.Describe(new Sq { S = 1 }.Area()) + " " + Util.Describe<int?>(null));
        Console.WriteLine(Util.CountWhere(new List<int> { 1, 2, 3, 4, 5, 6 }, v => v % 2 == 0) + " " + Util.Fill(3, "ab").Length + " " + Util.Fill(2, 1.5)[1]);
        Console.WriteLine(Util.Same(3, 3) + " " + Util.Same("a", "a" + "") + " " + Util.Same<object>(null, null) + " " + Util.Same(new Sq { S = 1 }, new Sq { S = 1 }) + " " + Util.Same(1.5, 2.5));
        Console.WriteLine(Util.Create<Widget>() + " " + Util.Create<Sq>().S + " " + Util.Create<int>());
        var nested = new Box<List<Box<int>>>(new List<Box<int>> { new Box<int>(1), new Box<int>(2) });
        Console.WriteLine(nested.Value.Count + " " + nested.Value[1] + " " + Box<int>.Instances);
    }
}
