// Exceptions: catch by type, nested try/finally/catch, finally on leave/return/break/continue,
// rethrow, exceptions crossing frames, exceptions thrown inside finally and catch blocks,
// runtime-raised exceptions (null, index, cast, divide), using/IDisposable.
using System;

class MyException : Exception
{
    public int Code;
    public MyException(string m, int code) : base(m) { Code = code; }
}

class OtherException : MyException
{
    public OtherException() : base("other", 7) { }
    public override string Message { get { return "custom message (" + base.Message + ")"; } }
}

class Res : IDisposable
{
    string name;
    public Res(string n) { name = n; Console.WriteLine("open " + n); }
    public void Dispose() { Console.WriteLine("dispose " + name); }
}

class Program
{
    static int depth;

    static void Thrower(int n)
    {
        try
        {
            depth++;
            if (n == 0) throw new MyException("bottom", 42);
            Thrower(n - 1);
        }
        finally
        {
            Console.WriteLine("unwind " + n);
        }
    }

    static int FinallyOnReturn()
    {
        int x = 1;
        try { x = 2; return x; }
        finally { x = 3; Console.WriteLine("finally after return, x=" + x); }
    }

    static string Nested(int mode)
    {
        string log = "";
        try
        {
            log += "A";
            try
            {
                log += "B";
                try
                {
                    log += "C";
                    if (mode == 1) throw new InvalidOperationException("io");
                    if (mode == 2) throw new MyException("my", 1);
                    if (mode == 3) throw new OtherException();
                    log += "D";
                }
                finally { log += "E"; }
                log += "F";
            }
            catch (MyException e)
            {
                log += "G(" + e.Code + ")";
                if (mode == 3) throw;
            }
            finally { log += "H"; }
            log += "I";
        }
        catch (InvalidOperationException) { log += "J"; }
        catch (Exception e) { log += "K:" + e.Message; }
        finally { log += "L"; }
        return log;
    }

    static void ThrowInFinally()
    {
        try
        {
            try { throw new Exception("first"); }
            finally { throw new Exception("second (replaces first)"); }
        }
        catch (Exception e) { Console.WriteLine("caught: " + e.Message); }
    }

    static void ThrowInCatch()
    {
        try
        {
            try { throw new MyException("inner", 5); }
            catch (MyException e) { Console.WriteLine("inner catch " + e.Code); throw new InvalidOperationException("from catch"); }
            finally { Console.WriteLine("inner finally"); }
        }
        catch (InvalidOperationException e) { Console.WriteLine("outer catch: " + e.Message); }
    }

    static int LoopWithFinally()
    {
        int count = 0;
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (i == 2) continue;
                if (i == 6) break;
                count += 10;
            }
            finally { count++; }
        }
        return count;
    }

    static string NullName(string s) { return s.Substring(1); }

    static void Main()
    {
        try { Thrower(3); }
        catch (MyException e) { Console.WriteLine("caught " + e.Message + " code=" + e.Code + " depth=" + depth); }
        Console.WriteLine(FinallyOnReturn());
        for (int m = 0; m <= 3; m++) Console.WriteLine("nested " + m + ": " + Nested(m));
        ThrowInFinally();
        ThrowInCatch();
        Console.WriteLine("loop " + LoopWithFinally());

        try { Console.WriteLine(NullName(null)); }
        catch (NullReferenceException e) { Console.WriteLine("NRE: " + e.Message); }
        try { int[] a = new int[3]; a[3] = 1; }
        catch (IndexOutOfRangeException e) { Console.WriteLine("IOORE: " + e.Message); }
        try { object o = "s"; int i = (int)o; Console.WriteLine(i); }
        catch (InvalidCastException e) { Console.WriteLine("ICE: " + e.Message); }
        try { int z = 0; Console.WriteLine(10 / z); }
        catch (ArithmeticException e) { Console.WriteLine("AE (" + (e is DivideByZeroException) + "): " + e.Message); }
        try { Node n = null; Console.WriteLine(n.Value); }
        catch (Exception e) { Console.WriteLine(e is NullReferenceException ? "typed NRE" : "other"); }
        try { throw new ArgumentOutOfRangeException("idx"); }
        catch (ArgumentException e) { Console.WriteLine(e.Message + " | " + e.ParamName); }
        try { throw new ArgumentNullException("arg"); }
        catch (Exception e) { Console.WriteLine(e.Message); }
        Console.WriteLine(new NotImplementedException().ToString());   // never thrown: no stack trace in .NET either
        Console.WriteLine(new MyException("text", 1).ToString());
        try { throw new Exception("outer", new MyException("inner", 3)); }
        catch (Exception e) { Console.WriteLine(e.Message + " <- " + e.InnerException.Message); }

        using (var r1 = new Res("one"))
        using (var r2 = new Res("two"))
        {
            Console.WriteLine("body");
        }
        try
        {
            using (new Res("three")) { throw new MyException("in using", 0); }
        }
        catch (MyException e) { Console.WriteLine("after using: " + e.Message); }

        int caught = 0;
        for (int i = 0; i < 1000; i++)
        {
            try { if (i % 3 == 0) throw new MyException("x", i); }
            catch (MyException e) { caught += e.Code; }
        }
        Console.WriteLine("caught sum " + caught);
        Console.WriteLine("done");
    }
}

class Node { public int Value; }
