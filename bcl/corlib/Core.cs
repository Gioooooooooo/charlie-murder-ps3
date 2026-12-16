// Core library for cil2c: the subset of System.* that the cil2c tests and the game use.
// Methods marked [RuntimeImport("sym")] have no IL body; cil2c turns a call to them
// into a direct call of the C function `sym` (runtime/cil_runtime.h or the C library).
using Cil2C.Runtime;

namespace Cil2C.Runtime
{
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor)]
    public sealed class RuntimeImportAttribute : System.Attribute
    {
        public RuntimeImportAttribute(string symbol) { }
    }

    internal static class RT
    {
        [RuntimeImport("cil_object_typename")] internal static extern string TypeName(object o);
        [RuntimeImport("cil_object_hashcode")] internal static extern int ObjectHash(object o);
        [RuntimeImport("cil_object_clone")] internal static extern object Clone(object o);
        [RuntimeImport("cil_object_same_type")] internal static extern bool SameType(object a, object b);
        [RuntimeImport("cil_valuetype_equals")] internal static extern bool ValueTypeEquals(object a, object b);
        [RuntimeImport("cil_valuetype_hashcode")] internal static extern int ValueTypeHash(object a);
        [RuntimeImport("cil_enum_tostring")] internal static extern string EnumToString(object e);
        [RuntimeImport("cil_enum_value")] internal static extern long EnumValue(object e);
        [RuntimeImport("cil_string_concat2")] internal static extern string Concat2(string a, string b);
        [RuntimeImport("cil_string_concat3")] internal static extern string Concat3(string a, string b, string c);
        [RuntimeImport("cil_string_concat4")] internal static extern string Concat4(string a, string b, string c, string d);
        [RuntimeImport("cil_string_concat_array")] internal static extern string ConcatArray(string[] values);
        [RuntimeImport("cil_string_concat_chars")] internal static unsafe extern string ConcatChars(char* a, int na, char* b, int nb, char* c, int nc, char* d, int nd);
        [RuntimeImport("cil_array_data")] internal static unsafe extern void* ArrayData(System.Array a);
        [RuntimeImport("cil_string_equals")] internal static extern bool StringEquals(string a, string b);
        [RuntimeImport("cil_string_hashcode")] internal static extern int StringHash(string s);
        [RuntimeImport("cil_string_compare_ordinal")] internal static extern int CompareOrdinal(string a, string b);
        [RuntimeImport("cil_string_substring")] internal static extern string Substring(string s, int start, int length);
        [RuntimeImport("cil_string_fill")] internal static extern string NewStringFill(char c, int count);
        [RuntimeImport("cil_string_from_chars")] internal static extern string NewStringFromChars(char[] chars, int start, int length);
        [RuntimeImport("cil_console_write")] internal static extern void ConsoleWrite(string s);
        [RuntimeImport("cil_console_newline")] internal static extern void ConsoleNewLine();
        [RuntimeImport("cil_fmt_i4")] internal static extern string FormatInt32(int v);
        [RuntimeImport("cil_fmt_u4")] internal static extern string FormatUInt32(uint v);
        [RuntimeImport("cil_fmt_i8")] internal static extern string FormatInt64(long v);
        [RuntimeImport("cil_fmt_u8")] internal static extern string FormatUInt64(ulong v);
        [RuntimeImport("cil_fmt_r4")] internal static extern string FormatSingle(float v);
        [RuntimeImport("cil_fmt_r8")] internal static extern string FormatDouble(double v);
        [RuntimeImport("cil_fmt_r8_fixed")] internal static extern string FormatFixed(double v, int decimals, bool group);
        [RuntimeImport("cil_fmt_hex")] internal static extern string FormatHex(ulong v, int digits, bool upper);
        [RuntimeImport("cil_fmt_char")] internal static extern string FormatChar(char v);
        [RuntimeImport("cil_parse_r8")] internal static extern double ParseDouble(string s, out bool ok);
        [RuntimeImport("cil_array_length")] internal static extern int ArrayLength(System.Array a);
        [RuntimeImport("cil_array_rank")] internal static extern int ArrayRank(System.Array a);
        [RuntimeImport("cil_array_get_length")] internal static extern int ArrayGetLength(System.Array a, int dimension);
        [RuntimeImport("cil_array_copy")] internal static extern void ArrayCopy(System.Array src, int srcIndex, System.Array dst, int dstIndex, int length);
        [RuntimeImport("cil_array_clear")] internal static extern void ArrayClear(System.Array a, int index, int length);
        [RuntimeImport("cil_gc_collect")] internal static extern void GCCollect();
        [RuntimeImport("cil_gc_total_memory")] internal static extern long GCTotalMemory();
        [RuntimeImport("cil_platform_ticks")] internal static extern long Ticks();
        [RuntimeImport("cil_platform_random_seed")] internal static extern int RandomSeed();
    }
}

namespace System
{
    public class Object
    {
        public Object() { }
        public virtual string ToString() { return RT.TypeName(this); }
        public virtual bool Equals(object obj) { return (object)this == obj; }
        public virtual int GetHashCode() { return RT.ObjectHash(this); }
        protected object MemberwiseClone() { return RT.Clone(this); }
        public static bool Equals(object objA, object objB)
        {
            if (objA == objB) return true;
            if (objA == null || objB == null) return false;
            return objA.Equals(objB);
        }
        public static bool ReferenceEquals(object objA, object objB) { return objA == objB; }
    }

    public abstract class ValueType
    {
        public override bool Equals(object obj) { return RT.ValueTypeEquals(this, obj); }
        public override int GetHashCode() { return RT.ValueTypeHash(this); }
        public override string ToString() { return RT.TypeName(this); }
    }

    public abstract class Enum : ValueType
    {
        public override string ToString() { return RT.EnumToString(this); }
        public override int GetHashCode() { long v = RT.EnumValue(this); return (int)v ^ (int)(v >> 32); }
        public override bool Equals(object obj) { return obj != null && RT.SameType(this, obj) && RT.EnumValue(this) == RT.EnumValue(obj); }
        public bool HasFlag(Enum flag)
        {
            if (flag == null) throw new ArgumentNullException("flag");
            long f = RT.EnumValue(flag);
            return (RT.EnumValue(this) & f) == f;
        }
    }

    public struct Void { }

    public struct Nullable<T> where T : struct
    {
        private bool hasValue;
        internal T value;

        public Nullable(T value) { this.value = value; hasValue = true; }
        public bool HasValue { get { return hasValue; } }
        public T Value
        {
            get
            {
                if (!hasValue) throw new InvalidOperationException("Nullable object must have a value.");
                return value;
            }
        }
        public T GetValueOrDefault() { return value; }
        public T GetValueOrDefault(T defaultValue) { return hasValue ? value : defaultValue; }
        public override bool Equals(object other)
        {
            if (!hasValue) return other == null;
            if (other == null) return false;
            return value.Equals(other);
        }
        public override int GetHashCode() { return hasValue ? value.GetHashCode() : 0; }
        public override string ToString() { return hasValue ? value.ToString() : ""; }
        public static implicit operator Nullable<T>(T value) { return new Nullable<T>(value); }
        public static explicit operator T(Nullable<T> value) { return value.Value; }
    }

    public abstract class Array
    {
        public int Length { get { return RT.ArrayLength(this); } }
        public long LongLength { get { return RT.ArrayLength(this); } }
        public int Rank { get { return RT.ArrayRank(this); } }
        public int GetLength(int dimension) { return RT.ArrayGetLength(this, dimension); }
        public int GetUpperBound(int dimension) { return RT.ArrayGetLength(this, dimension) - 1; }
        public int GetLowerBound(int dimension) { RT.ArrayGetLength(this, dimension); return 0; }

        public static void Copy(Array sourceArray, Array destinationArray, int length)
        {
            Copy(sourceArray, 0, destinationArray, 0, length);
        }
        public static void Copy(Array sourceArray, int sourceIndex, Array destinationArray, int destinationIndex, int length)
        {
            if (sourceArray == null) throw new ArgumentNullException("sourceArray");
            if (destinationArray == null) throw new ArgumentNullException("destinationArray");
            if (length < 0) throw new ArgumentOutOfRangeException("length", "Non-negative number required.");
            if (sourceIndex < 0) throw new ArgumentOutOfRangeException("sourceIndex", "Non-negative number required.");
            if (destinationIndex < 0) throw new ArgumentOutOfRangeException("destinationIndex", "Non-negative number required.");
            if (sourceIndex > sourceArray.Length - length) throw new ArgumentException("Source array was not long enough. Check the source index, length, and the array's lower bounds.", "sourceArray");
            if (destinationIndex > destinationArray.Length - length) throw new ArgumentException("Destination array was not long enough. Check the destination index, length, and the array's lower bounds.", "destinationArray");
            RT.ArrayCopy(sourceArray, sourceIndex, destinationArray, destinationIndex, length);
        }
        public static void Clear(Array array, int index, int length)
        {
            if (array == null) throw new ArgumentNullException("array");
            if (index < 0 || length < 0 || index > array.Length - length) throw new IndexOutOfRangeException();
            RT.ArrayClear(array, index, length);
        }
        public static void Clear(Array array) { Clear(array, 0, array.Length); }
        public static int IndexOf<T>(T[] array, T value)
        {
            if (array == null) throw new ArgumentNullException("array");
            var c = System.Collections.Generic.EqualityComparer<T>.Default;
            for (int i = 0; i < array.Length; i++) if (c.Equals(array[i], value)) return i;
            return -1;
        }
        public static void Resize<T>(ref T[] array, int newSize)
        {
            if (newSize < 0) throw new ArgumentOutOfRangeException("newSize", "Non-negative number required.");
            T[] a = array;
            if (a == null) { array = new T[newSize]; return; }
            if (a.Length != newSize)
            {
                T[] n = new T[newSize];
                Copy(a, 0, n, 0, a.Length > newSize ? newSize : a.Length);
                array = n;
            }
        }
        public static void Reverse<T>(T[] array)
        {
            int i = 0, j = array.Length - 1;
            while (i < j) { T t = array[i]; array[i] = array[j]; array[j] = t; i++; j--; }
        }
        public static void Sort<T>(T[] array) { Sort(array, 0, array.Length, System.Collections.Generic.Comparer<T>.Default); }
        public static void Sort<T>(T[] array, Comparison<T> comparison)
        {
            if (comparison == null) throw new ArgumentNullException("comparison");
            Sort(array, 0, array.Length, new System.Collections.Generic.ComparisonComparer<T>(comparison));
        }
        public static void Sort<T>(T[] array, int index, int length, System.Collections.Generic.IComparer<T> comparer)
        {
            if (comparer == null) comparer = System.Collections.Generic.Comparer<T>.Default;
            System.Collections.Generic.ArraySortHelper<T>.Sort(array, index, length, comparer);
        }
        public static T[] Empty<T>() { return EmptyArray<T>.Value; }
    }

    internal static class EmptyArray<T> { public static readonly T[] Value = new T[0]; }

    public abstract class Attribute { }

    public enum AttributeTargets
    {
        Assembly = 1, Module = 2, Class = 4, Struct = 8, Enum = 16, Constructor = 32, Method = 64,
        Property = 128, Field = 256, Event = 512, Interface = 1024, Parameter = 2048, Delegate = 4096,
        ReturnValue = 8192, GenericParameter = 16384, All = 32767
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public sealed class AttributeUsageAttribute : Attribute
    {
        private AttributeTargets _on;
        public AttributeUsageAttribute(AttributeTargets validOn) { _on = validOn; }
        public bool AllowMultiple { get; set; }
        public bool Inherited { get; set; }
        public AttributeTargets ValidOn { get { return _on; } }
    }

    [AttributeUsage(AttributeTargets.Parameter)] public sealed class ParamArrayAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Enum)] public class FlagsAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public sealed class ObsoleteAttribute : Attribute { public ObsoleteAttribute() { } public ObsoleteAttribute(string message) { } public ObsoleteAttribute(string message, bool error) { } }

    // System.Type and System.RuntimeTypeHandle: Runtime.cs
    public struct RuntimeFieldHandle { }
    public struct RuntimeMethodHandle { }

    public interface IDisposable { void Dispose(); }
    public interface ICloneable { object Clone(); }
    public interface IFormatProvider { }
    public interface IFormattable { string ToString(string format, IFormatProvider formatProvider); }
    public interface IComparable { int CompareTo(object obj); }
    public interface IComparable<in T> { int CompareTo(T other); }
    public interface IEquatable<T> { bool Equals(T other); }

    public static class GC
    {
        public static void Collect() { RT.GCCollect(); }
        public static long GetTotalMemory(bool forceFullCollection)
        {
            if (forceFullCollection) RT.GCCollect();
            return RT.GCTotalMemory();
        }
        public static void KeepAlive(object obj) { }
        public static void SuppressFinalize(object obj) { }
    }

    public static class Activator
    {
        // cil2c replaces the body for every T (MethodCompiler.ActivatorCreateInstance):
        // default(T) for value types, newobj T::.ctor() for classes.
        public static T CreateInstance<T>() { throw new NotSupportedException("Activator.CreateInstance<T> needs cil2c"); }
    }

    public static class Environment
    {
        public static int CurrentManagedThreadId { get { return 1; } }
        public static string NewLine { get { return "\n"; } }
        public static int TickCount { get { return (int)(RT.Ticks() / 10000); } }
        public static int ProcessorCount { get { return 1; } }
    }

    public static class Math
    {
        public const double PI = 3.14159265358979323846;
        public const double E = 2.7182818284590452354;

        public static int Abs(int value)
        {
            if (value < 0) { if (value == int.MinValue) throw new OverflowException("Negating the minimum value of a twos complement number is invalid."); return -value; }
            return value;
        }
        public static long Abs(long value)
        {
            if (value < 0) { if (value == long.MinValue) throw new OverflowException("Negating the minimum value of a twos complement number is invalid."); return -value; }
            return value;
        }
        public static short Abs(short value) { return (short)Abs((int)value); }
        [RuntimeImport("fabs")] public static extern double Abs(double value);
        [RuntimeImport("fabsf")] public static extern float Abs(float value);

        public static int Max(int a, int b) { return a >= b ? a : b; }
        public static int Min(int a, int b) { return a <= b ? a : b; }
        public static uint Max(uint a, uint b) { return a >= b ? a : b; }
        public static uint Min(uint a, uint b) { return a <= b ? a : b; }
        public static long Max(long a, long b) { return a >= b ? a : b; }
        public static long Min(long a, long b) { return a <= b ? a : b; }
        public static byte Max(byte a, byte b) { return a >= b ? a : b; }
        public static byte Min(byte a, byte b) { return a <= b ? a : b; }
        // .NET semantics: NaN if either is NaN; Max(-0, +0) = +0, Min(-0, +0) = -0
        public static double Max(double a, double b)
        {
            if (a > b) return a;
            if (a != a) return a;
            if (a == b) return IsNeg(a) ? b : a;
            return b;
        }
        public static double Min(double a, double b)
        {
            if (a < b) return a;
            if (a != a) return a;
            if (a == b) return IsNeg(a) ? a : b;
            return b;
        }
        public static float Max(float a, float b) { return (float)Max((double)a, (double)b); }
        public static float Min(float a, float b) { return (float)Min((double)a, (double)b); }
        static bool IsNeg(double d) { return d < 0 || (d == 0 && 1.0 / d < 0); }

        public static int Sign(int value) { return value < 0 ? -1 : (value > 0 ? 1 : 0); }
        public static int Sign(long value) { return value < 0 ? -1 : (value > 0 ? 1 : 0); }
        public static int Sign(double value)
        {
            if (value < 0) return -1;
            if (value > 0) return 1;
            if (value == 0) return 0;
            throw new ArithmeticException("Function does not accept floating point Not-a-Number values.");
        }
        public static int Sign(float value) { return Sign((double)value); }
        public static int Clamp(int value, int min, int max) { return value < min ? min : (value > max ? max : value); }
        public static float Clamp(float value, float min, float max) { return value < min ? min : (value > max ? max : value); }
        public static double Clamp(double value, double min, double max) { return value < min ? min : (value > max ? max : value); }

        [RuntimeImport("sqrt")] public static extern double Sqrt(double d);
        [RuntimeImport("floor")] public static extern double Floor(double d);
        [RuntimeImport("ceil")] public static extern double Ceiling(double d);
        [RuntimeImport("trunc")] public static extern double Truncate(double d);
        [RuntimeImport("pow")] public static extern double Pow(double x, double y);
        [RuntimeImport("sin")] public static extern double Sin(double d);
        [RuntimeImport("cos")] public static extern double Cos(double d);
        [RuntimeImport("tan")] public static extern double Tan(double d);
        [RuntimeImport("asin")] public static extern double Asin(double d);
        [RuntimeImport("acos")] public static extern double Acos(double d);
        [RuntimeImport("atan")] public static extern double Atan(double d);
        [RuntimeImport("atan2")] public static extern double Atan2(double y, double x);
        [RuntimeImport("sinh")] public static extern double Sinh(double d);
        [RuntimeImport("cosh")] public static extern double Cosh(double d);
        [RuntimeImport("tanh")] public static extern double Tanh(double d);
        [RuntimeImport("exp")] public static extern double Exp(double d);
        [RuntimeImport("log")] public static extern double Log(double d);
        [RuntimeImport("log10")] public static extern double Log10(double d);
        [RuntimeImport("fmod")] public static extern double IEEERemainderNotUsed(double x, double y);
        public static double Log(double a, double newBase) { return Log(a) / Log(newBase); }
        // Round half to even, like .NET (rint uses the default round-to-nearest-even mode).
        [RuntimeImport("rint")] public static extern double Round(double a);
        public static double Round(double value, int digits)
        {
            if (digits < 0 || digits > 15) throw new ArgumentOutOfRangeException("digits", "Rounding digits must be between 0 and 15, inclusive.");
            double p = 1;
            for (int i = 0; i < digits; i++) p *= 10;
            return Round(value * p) / p;
        }
    }

    public static class MathF
    {
        public static float Sqrt(float x) { return (float)Math.Sqrt(x); }
        public static float Sin(float x) { return (float)Math.Sin(x); }
        public static float Cos(float x) { return (float)Math.Cos(x); }
        public static float Abs(float x) { return Math.Abs(x); }
        public const float PI = 3.14159265f;
    }

    public class Random
    {
        // Knuth subtractive generator, the algorithm of .NET's Random(int seed); sequences match .NET.
        private int inext, inextp;
        private int[] SeedArray = new int[56];

        public Random() : this(RT.RandomSeed()) { }   // the ticks, or the automation's fixed seed
        public Random(int Seed)
        {
            int ii, mj, mk;
            int subtraction = (Seed == int.MinValue) ? int.MaxValue : Math.Abs(Seed);
            mj = 161803398 - subtraction;
            SeedArray[55] = mj;
            mk = 1;
            for (int i = 1; i < 55; i++)
            {
                if ((ii = 21 * i % 55) == 0) ii = 55;
                SeedArray[ii] = mk;
                mk = mj - mk;
                if (mk < 0) mk += int.MaxValue;
                mj = SeedArray[ii];
            }
            for (int k = 1; k < 5; k++)
            {
                for (int i = 1; i < 56; i++)
                {
                    int n = i + 30;
                    if (n >= 55) n -= 55;
                    SeedArray[i] -= SeedArray[1 + n];
                    if (SeedArray[i] < 0) SeedArray[i] += int.MaxValue;
                }
            }
            inext = 0;
            inextp = 21;
        }
        private int InternalSample()
        {
            int retVal;
            int locINext = inext, locINextp = inextp;
            if (++locINext >= 56) locINext = 1;
            if (++locINextp >= 56) locINextp = 1;
            retVal = SeedArray[locINext] - SeedArray[locINextp];
            if (retVal == int.MaxValue) retVal--;
            if (retVal < 0) retVal += int.MaxValue;
            SeedArray[locINext] = retVal;
            inext = locINext;
            inextp = locINextp;
            return retVal;
        }
        protected virtual double Sample() { return InternalSample() * (1.0 / int.MaxValue); }
        public virtual int Next() { return InternalSample(); }
        public virtual int Next(int maxValue)
        {
            if (maxValue < 0) throw new ArgumentOutOfRangeException("maxValue");
            return (int)(Sample() * maxValue);
        }
        public virtual int Next(int minValue, int maxValue)
        {
            if (minValue > maxValue) throw new ArgumentOutOfRangeException("minValue");
            long range = (long)maxValue - minValue;
            if (range <= int.MaxValue) return (int)(Sample() * range) + minValue;
            return (int)((long)(GetSampleForLargeRange() * range) + minValue);
        }
        private double GetSampleForLargeRange()
        {
            int result = InternalSample();
            bool negative = InternalSample() % 2 == 0;
            if (negative) result = -result;
            double d = result;
            d += (int.MaxValue - 1);
            d /= 2 * (uint)int.MaxValue - 1;
            return d;
        }
        public virtual double NextDouble() { return Sample(); }
    }

    public static class Console
    {
        public static void Write(string value) { if ((object)value != null) RT.ConsoleWrite(value); }
        public static void Write(object value) { if (value != null) Write(value.ToString()); }
        public static void Write(bool value) { Write(value ? "True" : "False"); }
        public static void Write(char value) { Write(RT.FormatChar(value)); }
        public static void Write(char[] buffer) { if (buffer != null) Write(new string(buffer)); }
        public static void Write(int value) { Write(RT.FormatInt32(value)); }
        public static void Write(uint value) { Write(RT.FormatUInt32(value)); }
        public static void Write(long value) { Write(RT.FormatInt64(value)); }
        public static void Write(ulong value) { Write(RT.FormatUInt64(value)); }
        public static void Write(float value) { Write(RT.FormatSingle(value)); }
        public static void Write(double value) { Write(RT.FormatDouble(value)); }
        public static void Write(string format, object arg0) { Write(string.Format(format, arg0)); }
        public static void Write(string format, object arg0, object arg1) { Write(string.Format(format, arg0, arg1)); }
        public static void Write(string format, object arg0, object arg1, object arg2) { Write(string.Format(format, arg0, arg1, arg2)); }
        public static void Write(string format, params object[] arg) { Write(string.Format(format, arg)); }
        public static void WriteLine() { RT.ConsoleNewLine(); }
        public static void WriteLine(string value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(object value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(bool value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(char value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(char[] buffer) { Write(buffer); RT.ConsoleNewLine(); }
        public static void WriteLine(int value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(uint value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(long value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(ulong value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(float value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(double value) { Write(value); RT.ConsoleNewLine(); }
        public static void WriteLine(string format, object arg0) { WriteLine(string.Format(format, arg0)); }
        public static void WriteLine(string format, object arg0, object arg1) { WriteLine(string.Format(format, arg0, arg1)); }
        public static void WriteLine(string format, object arg0, object arg1, object arg2) { WriteLine(string.Format(format, arg0, arg1, arg2)); }
        public static void WriteLine(string format, params object[] arg) { WriteLine(string.Format(format, arg)); }
    }
}

namespace System.Threading
{
    // Single-threaded runtime: these are correct as plain code today. When the runtime gets
    // threads they become [RuntimeImport]s of lwarx/stwcx. (PPU) and Interlocked* (Win32).
    public static class Interlocked
    {
        public static int Increment(ref int location) { return ++location; }
        public static int Decrement(ref int location) { return --location; }
        public static long Increment(ref long location) { return ++location; }
        public static int Add(ref int location, int value) { location += value; return location; }
        public static int Exchange(ref int location, int value) { int o = location; location = value; return o; }
        public static T Exchange<T>(ref T location, T value) where T : class { T o = location; location = value; return o; }
        public static int CompareExchange(ref int location, int value, int comparand)
        {
            int o = location;
            if (o == comparand) location = value;
            return o;
        }
        public static T CompareExchange<T>(ref T location, T value, T comparand) where T : class
        {
            T o = location;
            if ((object)o == (object)comparand) location = value;
            return o;
        }
    }

    public static class Monitor
    {
        public static void Enter(object obj) { if (obj == null) throw new ArgumentNullException("obj"); }
        public static void Enter(object obj, ref bool lockTaken) { Enter(obj); lockTaken = true; }
        public static void Exit(object obj) { if (obj == null) throw new ArgumentNullException("obj"); }
    }
}

namespace System.Reflection
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface)]
    public sealed class DefaultMemberAttribute : Attribute
    {
        public DefaultMemberAttribute(string memberName) { }
    }
}

namespace System.Runtime.CompilerServices
{
    public static class RuntimeHelpers
    {
        // Intercepted by cil2c (the data is copied from the field's RVA blob at compile time).
        public static extern void InitializeArray(Array array, RuntimeFieldHandle fldHandle);
    }
    [AttributeUsage(AttributeTargets.All)] public sealed class CompilerGeneratedAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Property)] public sealed class IndexerNameAttribute : Attribute { public IndexerNameAttribute(string indexerName) { } }
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class | AttributeTargets.Assembly)] public sealed class ExtensionAttribute : Attribute { }
    public static class IsVolatile { }
}
