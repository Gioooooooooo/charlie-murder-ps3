// Boxing/unboxing of primitives, enums and structs, enum ToString (plain and [Flags]),
// Nullable<T>: HasValue/Value/GetValueOrDefault, lifted operators, boxing to null,
// unboxing to T?, `is` patterns, InvalidCastException on wrong unbox.
using System;

enum Color { Red, Green = 5, Blue }
enum Small : byte { A = 1, B = 200 }
enum Big : long { Huge = 1L << 40, Neg = -3 }
[Flags] enum Perm { None = 0, Read = 1, Write = 2, Exec = 4, All = 7 }

struct Point { public int X, Y; public override string ToString() { return X + ":" + Y; } }

class Program
{
    static object Box<T>(T v) { return v; }
    static string Describe(object o)
    {
        if (o is int i) return "int " + i;
        if (o is string s) return "string " + s;
        if (o is Color c) return "Color " + c;
        if (o is Point p) return "Point " + p;
        if (o == null) return "null";
        return "other " + o;
    }
    static int? Parse(string s) { if (s.Length == 0) return null; return s.Length * 10; }

    static void Main()
    {
        object o = 42;
        int back = (int)o;
        Console.WriteLine(back + 1);
        object d = 2.5; object l = 7L; object ch = 'z'; object bo = true; object by = (byte)200;
        Console.WriteLine(d + " " + l + " " + ch + " " + bo + " " + by);
        Console.WriteLine(o.Equals(42) + " " + o.Equals(42L) + " " + d.Equals(2.5) + " " + ch.Equals('z'));
        try { long bad = (long)o; Console.WriteLine(bad); }
        catch (InvalidCastException) { Console.WriteLine("unbox int as long -> InvalidCastException"); }
        try { object n = null; int bad = (int)n; Console.WriteLine(bad); }
        catch (NullReferenceException) { Console.WriteLine("unbox null -> NullReferenceException"); }

        Color c = Color.Blue;
        Console.WriteLine(c + " " + Color.Red + " " + (Color)5 + " " + (Color)42 + " " + (int)c);
        Console.WriteLine(Small.B + " " + (Small)7 + " " + Big.Huge + " " + Big.Neg + " " + (long)Big.Huge);
        Console.WriteLine((Perm.Read | Perm.Write) + " | " + Perm.All + " | " + Perm.None + " | " + (Perm)8 + " | " + (Perm.Exec | Perm.Read));
        Console.WriteLine((Perm.All & ~Perm.Write) + " " + Perm.All.HasFlag(Perm.Exec) + " " + (Perm.Read).HasFlag(Perm.Write));
        object ec = Color.Green;
        Console.WriteLine(ec + " " + (int)(Color)ec + " " + ec.Equals(Color.Green) + " " + ec.Equals(5));
        Color parsedBack = (Color)(int)ec;
        switch (parsedBack) { case Color.Green: Console.WriteLine("switch green"); break; default: Console.WriteLine("switch other"); break; }

        foreach (var x in new object[] { 1, "two", Color.Red, new Point { X = 3, Y = 4 }, null, 5.5 }) Console.WriteLine(Describe(x));
        Console.WriteLine(Box(7) + " " + Box("s") + " " + Box(Color.Blue) + " " + Box(new Point { X = 1 }));

        int? a = 5, b = null, cc = Parse("abc"), dd = Parse("");
        Console.WriteLine(a.HasValue + " " + b.HasValue + " " + a.Value + " " + b.GetValueOrDefault() + " " + b.GetValueOrDefault(-1));
        Console.WriteLine((a + 1) + " [" + (a + b) + "] " + (a * cc) + " " + (cc ?? 0) + " " + (dd ?? -9));
        Console.WriteLine((a > 3) + " " + (b > 3) + " " + (a == 5) + " " + (b == null) + " " + (a != b));
        object boxedA = a, boxedB = b;
        Console.WriteLine((boxedA != null) + " " + (boxedB == null) + " " + boxedA + " " + (boxedA is int));
        int? unboxed = (int?)boxedA, unboxedNull = (int?)boxedB;
        Console.WriteLine(unboxed + " " + unboxedNull.HasValue);
        try { Console.WriteLine(b.Value); }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        Point? pp = new Point { X = 9, Y = 8 };
        Console.WriteLine(pp.Value.X + " " + pp + " " + (pp.HasValue ? "has" : "none"));
        double? dn = null;
        Console.WriteLine("[" + dn + "] " + (dn ?? 1.5) + " " + dn.GetValueOrDefault());
        Color? cn = Color.Green;
        Console.WriteLine(cn + " " + (cn == Color.Green));

        // boxed value types behave as copies
        Point pt = new Point { X = 1, Y = 1 };
        object bp = pt;
        pt.X = 100;
        Console.WriteLine(bp + " " + pt);
        object[] many = new object[5];
        for (int i = 0; i < many.Length; i++) many[i] = i * i;
        int sum = 0;
        foreach (object m in many) sum += (int)m;
        Console.WriteLine(sum);
    }
}
