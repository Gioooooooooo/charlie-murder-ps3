// Value types: copies, ref/out/in parameters, ldobj/stobj/initobj, struct methods
// mutating `this`, nested structs, structs holding references (GC), arrays of structs,
// ref locals/returns into arrays and fields, default(T), ValueType.Equals.
using System;

struct Vec2
{
    public float X, Y;
    public Vec2(float x, float y) { X = x; Y = y; }
    public float Dot(Vec2 o) { return X * o.X + Y * o.Y; }
    public void Scale(float s) { X *= s; Y *= s; }
    public static Vec2 operator +(Vec2 a, Vec2 b) { return new Vec2(a.X + b.X, a.Y + b.Y); }
    public override string ToString() { return "(" + X + ", " + Y + ")"; }
}

struct Rect
{
    public Vec2 Min, Max;
    public string Tag;
    public float Area { get { return (Max.X - Min.X) * (Max.Y - Min.Y); } }
}

struct Plain { public int A; public long B; public byte C; }

struct Big
{
    public long A, B, C, D, E, F, G, H;
    public long Sum() { return A + B + C + D + E + F + G + H; }
}

class Holder
{
    public Vec2 Pos;
    public Rect Box;
    public static Vec2 Origin;
}

class Program
{
    static void Swap(ref int a, ref int b) { int t = a; a = b; b = t; }
    static void SwapV(ref Vec2 a, ref Vec2 b) { Vec2 t = a; a = b; b = t; }
    static bool TryDiv(int a, int b, out int q, out int r)
    {
        if (b == 0) { q = 0; r = 0; return false; }
        q = a / b; r = a % b; return true;
    }
    static float LenSq(in Vec2 v) { return v.X * v.X + v.Y * v.Y; }
    static void Mutate(Vec2 copy) { copy.X = 999; }
    static ref int Pick(int[] arr, int i) { return ref arr[i]; }
    static Big MakeBig(long seed)
    {
        Big b = default(Big);
        b.A = seed; b.B = seed * 2; b.C = seed * 3; b.D = seed * 4; b.E = seed * 5; b.F = seed * 6; b.G = seed * 7; b.H = seed * 8;
        return b;
    }

    static void Main()
    {
        var a = new Vec2(1, 2);
        var b = a;
        b.X = 10;
        Console.WriteLine(a + " " + b);
        Mutate(a);
        Console.WriteLine(a);
        a.Scale(3);
        Console.WriteLine(a + " dot " + a.Dot(new Vec2(0.5f, 0.25f)));
        Console.WriteLine((a + b).ToString());
        SwapV(ref a, ref b);
        Console.WriteLine(a + " " + b);
        int x = 1, y = 2;
        Swap(ref x, ref y);
        Console.WriteLine(x + " " + y);
        int q, r;
        Console.WriteLine(TryDiv(17, 5, out q, out r) + " " + q + " " + r);
        Console.WriteLine(TryDiv(1, 0, out q, out r) + " " + q + " " + r);
        Console.WriteLine(LenSq(new Vec2(3, 4)));

        var rect = new Rect { Min = new Vec2(1, 1), Max = new Vec2(4, 5), Tag = "r" + 1 };
        var rect2 = rect;
        rect2.Max.X = 11;
        Console.WriteLine(rect.Area + " " + rect2.Area + " " + rect.Tag + rect2.Tag);

        var h = new Holder();
        h.Pos.X = 5;
        h.Pos.Scale(2);
        h.Box.Max.Y = 3;
        h.Box.Max.X = 2;
        Holder.Origin.Y = -1;
        Holder.Origin.Scale(4);
        Console.WriteLine(h.Pos + " " + h.Box.Area + " " + Holder.Origin);

        var vs = new Vec2[4];
        for (int i = 0; i < vs.Length; i++) vs[i] = new Vec2(i, i * i);
        vs[2].Scale(10);
        ref Vec2 slot = ref vs[3];
        slot.Y = -7;
        foreach (var v in vs) Console.Write(v + " ");
        Console.WriteLine();

        int[] arr = { 1, 2, 3 };
        Pick(arr, 1) = 42;
        ref int r0 = ref Pick(arr, 0);
        r0 += 100;
        Console.WriteLine(arr[0] + " " + arr[1] + " " + arr[2]);

        Plain p1 = new Plain { A = 1, B = 2, C = 3 }, p2 = new Plain { A = 1, B = 2, C = 3 }, p3 = default(Plain);
        Console.WriteLine(p1.Equals(p2) + " " + p1.Equals(p3) + " " + p1.Equals((object)"x"));
        object boxed = p1;
        p1.A = 50;
        Console.WriteLine(((Plain)boxed).A + " " + p1.A);

        Big big = MakeBig(3);
        Big big2 = big;
        big2.H = 0;
        Console.WriteLine(big.Sum() + " " + big2.Sum() + " " + MakeBig(1000000000000L).Sum());

        var rects = new Rect[100];
        for (int i = 0; i < rects.Length; i++) rects[i] = new Rect { Tag = "tag" + i, Max = new Vec2(i, 1) };
        GC.Collect();
        int tagLen = 0; float area = 0;
        for (int i = 0; i < rects.Length; i++) { tagLen += rects[i].Tag.Length; area += rects[i].Area; }
        Console.WriteLine(tagLen + " " + area);

        Vec2 d = default;
        Console.WriteLine(d + " " + default(Plain).B + " " + new Vec2().Dot(a));
    }
}
