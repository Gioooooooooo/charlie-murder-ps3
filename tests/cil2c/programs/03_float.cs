// Floating point arithmetic, float<->int conversions (incl. NaN/overflow edge cases with
// .NET 9 saturating semantics), checked conversions, shortest round-trip formatting.
using System;

class Program
{
    static double D(double x) { return x; }
    static float F(float x) { return x; }

    static void Main()
    {
        double x = D(1.5), y = D(-0.1);
        Console.WriteLine(x + y); Console.WriteLine(x * y); Console.WriteLine(x / y); Console.WriteLine(x % D(0.4)); Console.WriteLine(-x);
        Console.WriteLine(D(-7.5) % D(2)); Console.WriteLine(F(7.5f) % F(-2f));
        Console.WriteLine(D(1.0) / D(0.0)); Console.WriteLine(D(-1.0) / D(0.0)); Console.WriteLine(D(0.0) / D(0.0));
        Console.WriteLine(D(1e300) * D(1e10)); Console.WriteLine(D(123456789012345678.0)); Console.WriteLine(D(1e-7)); Console.WriteLine(D(0.0001));
        Console.WriteLine(D(0.00001)); Console.WriteLine(D(1e14)); Console.WriteLine(D(1e15)); Console.WriteLine(D(1e16)); Console.WriteLine(D(0.1) + D(0.2));
        Console.WriteLine(D(-0.0)); Console.WriteLine(D(double.Epsilon)); Console.WriteLine(double.MaxValue); Console.WriteLine(double.MinValue);
        Console.WriteLine(D(100)); Console.WriteLine(D(-60)); Console.WriteLine(D(1234567.125)); Console.WriteLine(D(1.0 / 3.0)); Console.WriteLine(D(2.0 / 3.0));
        Console.WriteLine(F(0.1f)); Console.WriteLine(F(1.0f) / F(3.0f)); Console.WriteLine(F(16777217f)); Console.WriteLine(F(1e20f)); Console.WriteLine(float.MaxValue);
        Console.WriteLine(F(1.5e-10f)); Console.WriteLine(F(-123.456f)); Console.WriteLine(F(1e7f)); Console.WriteLine(F(12345678f));

        // conversions (C# emits conv.i4 / conv.u4 / conv.i8 / conv.u8 / conv.r.un ...)
        Console.WriteLine((int)D(2.9)); Console.WriteLine((int)D(-2.9)); Console.WriteLine((long)D(-1e18)); Console.WriteLine((uint)D(3e9));
        Console.WriteLine((ulong)D(1.8e19)); Console.WriteLine((byte)D(255.9)); Console.WriteLine((short)D(-300.7)); Console.WriteLine((char)D(65.2));
        Console.WriteLine((int)D(double.NaN)); Console.WriteLine((int)D(1e20)); Console.WriteLine((int)D(-1e20)); Console.WriteLine((long)D(1e30));
        Console.WriteLine((long)D(-1e30)); Console.WriteLine((uint)D(-5.0)); Console.WriteLine((ulong)D(-5.0)); Console.WriteLine((uint)D(1e12)); Console.WriteLine((ulong)D(double.NaN));
        Console.WriteLine((int)F(2147483520f)); Console.WriteLine((long)F(-9.2233720e18f));
        Console.WriteLine((double)long.MaxValue); Console.WriteLine((float)D(0.1)); Console.WriteLine((double)F(0.1f));
        ulong um = ulong.MaxValue; uint uim = uint.MaxValue;
        Console.WriteLine((double)um); Console.WriteLine((float)uim); Console.WriteLine((double)(um - 1000)); Console.WriteLine((float)(long)-3);
        try { checked { int i = (int)D(3e9); Console.WriteLine(i); } } catch (OverflowException) { Console.WriteLine("checked double->int overflow"); }
        try { checked { int i = (int)D(double.NaN); Console.WriteLine(i); } } catch (OverflowException) { Console.WriteLine("checked NaN->int overflow"); }
        try { checked { uint i = (uint)D(-1.0); Console.WriteLine(i); } } catch (OverflowException) { Console.WriteLine("checked -1.0->uint overflow"); }
        try { checked { ulong i = (ulong)D(1.9e19); Console.WriteLine(i); } } catch (OverflowException) { Console.WriteLine("checked 1.9e19->ulong overflow"); }
        Console.WriteLine(checked((int)D(-2147483648.9))); Console.WriteLine(checked((uint)D(-0.9))); Console.WriteLine(checked((long)D(9.2e18)));

        Console.WriteLine(Math.Sqrt(D(2))); Console.WriteLine(Math.Floor(D(-1.5))); Console.WriteLine(Math.Ceiling(D(1.2))); Console.WriteLine(Math.Abs(D(-3.25)));
        Console.WriteLine(Math.Max(D(1), D(2))); Console.WriteLine(Math.Min(D(-1), D(2))); Console.WriteLine(Math.Pow(D(2), D(10))); Console.WriteLine(Math.Abs(F(-2.5f)));
        Console.WriteLine(Math.Sin(D(0.5))); Console.WriteLine(Math.Cos(D(0.5))); Console.WriteLine(Math.Atan2(D(1), D(2))); Console.WriteLine(Math.Round(D(2.5))); Console.WriteLine(Math.Round(D(3.5))); Console.WriteLine(Math.Round(D(-2.5)));
        Console.WriteLine(D(1.0) < D(double.NaN)); Console.WriteLine(D(1.0) >= D(double.NaN)); Console.WriteLine(!(D(1.0) < D(double.NaN)));
        Console.WriteLine(D(double.NaN) == D(double.NaN)); Console.WriteLine(D(double.NaN) != D(double.NaN)); Console.WriteLine(double.IsNaN(D(0) / D(0)));
        Console.WriteLine(F(float.NaN) > F(1f)); Console.WriteLine(F(float.NaN) <= F(1f));
        float acc = 0; for (int i = 0; i < 100; i++) acc += F(0.01f); Console.WriteLine(acc);
        double s = 0; for (int i = 1; i <= 1000; i++) s += 1.0 / i; Console.WriteLine(s);
        float fs = 1; for (int i = 0; i < 30; i++) fs = fs * F(1.1f) - F(0.05f); Console.WriteLine(fs);
    }
}
