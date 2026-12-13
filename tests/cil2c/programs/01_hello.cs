// Console output paths and primitive ToString. The exit code is checked too.
using System;

class Program
{
    static int Main()
    {
        Console.WriteLine("Hello from cil2c");
        Console.WriteLine(42);
        Console.WriteLine(-7L);
        Console.WriteLine(3.5);
        Console.WriteLine(true);
        Console.WriteLine(false);
        Console.WriteLine('x');
        Console.WriteLine(1.0f / 3.0f);
        Console.WriteLine(uint.MaxValue);
        Console.WriteLine(ulong.MaxValue);
        Console.WriteLine(long.MinValue);
        Console.WriteLine(int.MinValue);
        Console.WriteLine((object)null);
        Console.WriteLine((string)null);
        Console.WriteLine("");
        int i = 5; double d = 2.25; char c = 'q'; bool b = true; long l = 1L << 40;
        Console.WriteLine("i=" + i + " d=" + d + " c=" + c + " b=" + b + " l=" + l);
        string u = "unicode: \u00e9\u4e2d\U0001F600";
        foreach (char ch in u) Console.Write((int)ch + " ");
        Console.WriteLine(u.Length);
        Console.Write("no newline");
        Console.Write(' ');
        Console.Write(123);
        Console.WriteLine();
        object o = new object();
        Console.WriteLine(o);
        Console.WriteLine(new Program());
        return 3;
    }
}
