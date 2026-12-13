// Static constructors (precise: run before first static method call / instance creation /
// field access, exactly once), beforefieldinit initializers, static fields in generic
// types, initialization order across classes, volatile statics, exceptions from .cctor.
using System;

class Log { public static string Text = ""; public static void W(string s) { Text += s + ";"; } }

class Precise
{
    public static int Value;
    static Precise() { Log.W("Precise.cctor"); Value = 42; }
    public static void Touch() { Log.W("Precise.Touch"); }
    public Precise() { Log.W("Precise.ctor"); }
}

class Lazy2
{
    public static readonly int[] Table = Build();
    static int[] Build() { var t = new int[8]; for (int i = 0; i < 8; i++) t[i] = i * 3; return t; }
}

class Chain
{
    public static int A = B.Value + 1;
    static Chain() { Log.W("Chain.cctor A=" + A); }
}
class B
{
    public static int Value;
    static B() { Log.W("B.cctor"); Value = 10; }
}

class Gen<T>
{
    public static int Count;
    public static string Name;
    static Gen() { Name = "Gen" + (default(T) == null ? "Ref" : "Val"); Log.W("Gen.cctor " + Name); }
    public static void Inc() { Count++; }
}

class Bad
{
    public static int X = 1;
    static Bad() { if (X == 1) throw new InvalidOperationException("cctor failed"); }
}

class Flags
{
    public static volatile bool Stop;
    public static volatile int Counter;
}

class Program
{
    static void Main()
    {
        Log.W("main start");
        Precise.Touch();
        Log.W("after touch");
        Console.WriteLine(Precise.Value);
        new Precise();
        Console.WriteLine(Log.Text);
        Log.Text = "";
        Console.WriteLine(Lazy2.Table[5] + " " + Lazy2.Table.Length);
        Console.WriteLine(Chain.A);
        Console.WriteLine(Log.Text);
        Log.Text = "";
        Gen<int>.Inc(); Gen<int>.Inc(); Gen<string>.Inc();
        Console.WriteLine(Gen<int>.Count + " " + Gen<string>.Count + " " + Gen<int>.Name + " " + Gen<string>.Name + " " + Gen<double>.Count);
        Console.WriteLine(Log.Text);
        try { Console.WriteLine(Bad.X); }
        catch (TypeInitializationException e) { Console.WriteLine("TypeInitializationException: " + e.InnerException.Message); }
        catch (InvalidOperationException e) { Console.WriteLine("raw: " + e.Message); }
        Flags.Stop = true;
        for (int i = 0; i < 1000; i++) Flags.Counter++;
        Console.WriteLine(Flags.Stop + " " + Flags.Counter);
    }
}
