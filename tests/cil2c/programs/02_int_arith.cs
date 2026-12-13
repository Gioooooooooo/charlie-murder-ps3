// Integer arithmetic per ECMA-335: wrap-around, shifts, signed/unsigned division,
// checked arithmetic and conversions, int64 on every path.
using System;

class Program
{
    static int Sink;
    static int Id(int x) { return x; }
    static long IdL(long x) { return x; }
    static uint IdU(uint x) { return x; }
    static ulong IdUL(ulong x) { return x; }

    static void Main()
    {
        int a = Id(1000000007), b = Id(-12345);
        Console.WriteLine(a + b); Console.WriteLine(a - b); Console.WriteLine(a * b);
        Console.WriteLine(a / b); Console.WriteLine(a % b); Console.WriteLine(b / 7); Console.WriteLine(b % 7);
        Console.WriteLine(a << 3); Console.WriteLine(b >> 3); Console.WriteLine((uint)b >> 3); Console.WriteLine(a << Id(35)); Console.WriteLine(b >> Id(33));
        Console.WriteLine(a & b); Console.WriteLine(a | b); Console.WriteLine(a ^ b); Console.WriteLine(~a); Console.WriteLine(-b);
        int max = Id(int.MaxValue);
        Console.WriteLine(max + 1);
        Console.WriteLine(int.MinValue / Id(1));
        Console.WriteLine(-Id(int.MinValue));

        long la = IdL(0x123456789ABCDEFL), lb = IdL(-987654321L);
        Console.WriteLine(la * lb); Console.WriteLine(la / lb); Console.WriteLine(la % lb);
        Console.WriteLine(la >> 7); Console.WriteLine(la << 60); Console.WriteLine((ulong)lb >> 1); Console.WriteLine(la << Id(65));
        Console.WriteLine(la + long.MaxValue); Console.WriteLine(~la); Console.WriteLine(la ^ lb);

        uint ua = IdU(4000000000u), ub = IdU(3u);
        Console.WriteLine(ua / ub); Console.WriteLine(ua % ub); Console.WriteLine(ua + ua); Console.WriteLine(ua > ub); Console.WriteLine((int)ua < (int)ub);
        Console.WriteLine(ua * ub); Console.WriteLine(ub - ua);
        ulong uLa = IdUL(18000000000000000000UL);
        Console.WriteLine(uLa / 7); Console.WriteLine(uLa % 1000); Console.WriteLine(uLa > 5); Console.WriteLine((long)uLa); Console.WriteLine(uLa >> 3);

        // mixed widths
        Console.WriteLine(a + la); Console.WriteLine(ua + la); Console.WriteLine((long)ua * 2); Console.WriteLine((ulong)b);
        Console.WriteLine((int)la); Console.WriteLine((uint)lb); Console.WriteLine((short)a); Console.WriteLine((byte)b);

        // checked arithmetic and conversions
        try { checked { Sink = max + Id(1); } Console.WriteLine("no overflow?"); }
        catch (OverflowException e) { Console.WriteLine("OverflowException: " + e.Message); }
        try { checked { Sink = (int)IdL(1L << 40); } Console.WriteLine("no overflow?"); }
        catch (OverflowException) { Console.WriteLine("conv.ovf.i4 overflow"); }
        try { Sink = a / Id(0); } catch (DivideByZeroException e) { Console.WriteLine(e.Message); }
        try { Sink = a % Id(0); } catch (DivideByZeroException) { Console.WriteLine("rem by zero"); }
        try { Console.WriteLine(la / IdL(0)); } catch (DivideByZeroException) { Console.WriteLine("long div by zero"); }
        try { Sink = int.MinValue / Id(-1); } catch (OverflowException e) { Console.WriteLine("min/-1: " + e.Message); }
        try { Sink = int.MinValue % Id(-1); Console.WriteLine("min%-1 = " + Sink); } catch (OverflowException) { Console.WriteLine("min%-1 overflow"); }
        try { checked { ulong x = uLa * IdUL(2); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("ulong mul overflow"); }
        try { checked { uint x = IdU(1) - IdU(2); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("uint sub overflow"); }
        try { checked { long x = IdL(long.MaxValue) + 1; Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("long add overflow"); }
        try { checked { long x = IdL(long.MinValue) * -1; Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("long mul overflow"); }
        try { checked { uint x = (uint)Id(-1); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("conv.ovf.u4 overflow"); }
        try { checked { int x = (int)IdU(3000000000u); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("conv.ovf.i4.un overflow"); }
        try { checked { byte x = (byte)Id(255); Console.WriteLine(x); x = (byte)Id(256); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("conv.ovf.u1 overflow"); }
        try { checked { sbyte x = (sbyte)Id(-128); Console.WriteLine(x); x = (sbyte)Id(-129); Console.WriteLine(x); } } catch (OverflowException) { Console.WriteLine("conv.ovf.i1 overflow"); }
        checked { Console.WriteLine(Id(1000) * Id(1000)); Console.WriteLine(IdL(3000000000L) * 3); Console.WriteLine((ushort)Id(65535)); }

        Console.WriteLine(unchecked((byte)Id(300))); Console.WriteLine(unchecked((sbyte)Id(200))); Console.WriteLine(unchecked((short)Id(70000)));
        Console.WriteLine(unchecked((ushort)Id(-1))); Console.WriteLine((char)Id(65)); Console.WriteLine((int)(char)Id(-1));

        long fact = 1; for (int i = 1; i <= 20; i++) fact *= i; Console.WriteLine(fact);
        int h = 0; for (int i = 0; i < 1000; i++) h = h * 31 + i; Console.WriteLine(h);
        uint crc = 0xFFFFFFFF;
        for (int i = 0; i < 256; i++)
        {
            crc ^= (uint)i;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        Console.WriteLine(~crc);
        ulong x64 = 88172645463325252UL;
        for (int i = 0; i < 10; i++) { x64 ^= x64 << 13; x64 ^= x64 >> 7; x64 ^= x64 << 17; }
        Console.WriteLine(x64);
        Console.WriteLine(int.MaxValue.CompareTo(Id(5))); Console.WriteLine(Id(7).Equals(7)); Console.WriteLine(Id(7).GetHashCode());
    }
}
