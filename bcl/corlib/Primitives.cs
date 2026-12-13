// Primitive value types. Each has a single instance field m_value of its own type;
// cil2c maps these types to C scalars (int32_t, double, ...) and treats m_value
// as the scalar itself.
using Cil2C.Runtime;

namespace System
{
    public struct Boolean : IComparable, IComparable<bool>, IEquatable<bool>
    {
        private bool m_value;
        public static readonly string TrueString = "True";
        public static readonly string FalseString = "False";
        public override string ToString() { return m_value ? "True" : "False"; }
        public override int GetHashCode() { return m_value ? 1 : 0; }
        public override bool Equals(object obj) { return obj is bool && ((bool)obj) == m_value; }
        public bool Equals(bool obj) { return obj == m_value; }
        public int CompareTo(bool value) { return m_value == value ? 0 : (m_value ? 1 : -1); }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((bool)obj); }
        public static bool Parse(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            string t = value.Trim();
            if (t.Length == 4 && t.ToLowerInvariant() == "true") return true;
            if (t.Length == 5 && t.ToLowerInvariant() == "false") return false;
            throw new FormatException("String '" + value + "' was not recognized as a valid Boolean.");
        }
    }

    public struct Char : IComparable, IComparable<char>, IEquatable<char>
    {
        private char m_value;
        public const char MaxValue = (char)0xFFFF;
        public const char MinValue = (char)0;
        public override string ToString() { return RT.FormatChar(m_value); }
        public static string ToString(char c) { return RT.FormatChar(c); }
        public override int GetHashCode() { return (int)m_value | ((int)m_value << 16); }
        public override bool Equals(object obj) { return obj is char && ((char)obj) == m_value; }
        public bool Equals(char obj) { return obj == m_value; }
        public int CompareTo(char value) { return m_value - value; }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((char)obj); }
        public static bool IsDigit(char c) { return c >= '0' && c <= '9'; }
        public static bool IsLetter(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= 0xC0 && c != 0xD7 && c != 0xF7 && c < 0x250); }
        public static bool IsLetterOrDigit(char c) { return IsLetter(c) || IsDigit(c); }
        public static bool IsUpper(char c) { return c >= 'A' && c <= 'Z'; }
        public static bool IsLower(char c) { return c >= 'a' && c <= 'z'; }
        public static bool IsPunctuation(char c) { return (c >= '!' && c <= '/' && c != '$' && c != '+') || c == ':' || c == ';' || c == '?' || c == '@' || (c >= '[' && c <= ']') || c == '_' || c == '{' || c == '}'; }
        public static bool IsWhiteSpace(char c) { return c == ' ' || (c >= '\t' && c <= '\r') || c == 0xA0 || c == 0x85 || c == 0x2028 || c == 0x2029 || c == 0x3000 || (c >= 0x2000 && c <= 0x200A); }
        public static bool IsSurrogate(char c) { return c >= 0xD800 && c <= 0xDFFF; }
        public static char ToUpper(char c) { return (c >= 'a' && c <= 'z') ? (char)(c - 32) : c; }
        public static char ToLower(char c) { return (c >= 'A' && c <= 'Z') ? (char)(c + 32) : c; }
        public static char ToUpperInvariant(char c) { return ToUpper(c); }
        public static char ToLowerInvariant(char c) { return ToLower(c); }
    }

    public struct SByte : IComparable, IComparable<sbyte>, IEquatable<sbyte>, IFormattable
    {
        private sbyte m_value;
        public const sbyte MaxValue = 127;
        public const sbyte MinValue = -128;
        public override string ToString() { return RT.FormatInt32(m_value); }
        public string ToString(string format) { return Number.FormatInt64(m_value, format, 8); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return m_value; }
        public override bool Equals(object obj) { return obj is sbyte && ((sbyte)obj) == m_value; }
        public bool Equals(sbyte obj) { return obj == m_value; }
        public int CompareTo(sbyte value) { return m_value - value; }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((sbyte)obj); }
    }

    public struct Byte : IComparable, IComparable<byte>, IEquatable<byte>, IFormattable
    {
        private byte m_value;
        public const byte MaxValue = 255;
        public const byte MinValue = 0;
        public override string ToString() { return RT.FormatInt32(m_value); }
        public string ToString(string format) { return Number.FormatUInt64(m_value, format); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return m_value; }
        public override bool Equals(object obj) { return obj is byte && ((byte)obj) == m_value; }
        public bool Equals(byte obj) { return obj == m_value; }
        public int CompareTo(byte value) { return m_value - value; }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((byte)obj); }
        public static byte Parse(string s) { long v = Number.ParseInt64(s); if (v < 0 || v > 255) throw new OverflowException("Value was either too large or too small for an unsigned byte."); return (byte)v; }
    }

    public struct Int16 : IComparable, IComparable<short>, IEquatable<short>, IFormattable
    {
        private short m_value;
        public const short MaxValue = 32767;
        public const short MinValue = -32768;
        public override string ToString() { return RT.FormatInt32(m_value); }
        public string ToString(string format) { return Number.FormatInt64(m_value, format, 16); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return (int)(ushort)m_value | ((int)m_value << 16); }
        public override bool Equals(object obj) { return obj is short && ((short)obj) == m_value; }
        public bool Equals(short obj) { return obj == m_value; }
        public int CompareTo(short value) { return m_value - value; }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((short)obj); }
    }

    public struct UInt16 : IComparable, IComparable<ushort>, IEquatable<ushort>, IFormattable
    {
        private ushort m_value;
        public const ushort MaxValue = 65535;
        public const ushort MinValue = 0;
        public override string ToString() { return RT.FormatInt32(m_value); }
        public string ToString(string format) { return Number.FormatUInt64(m_value, format); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return m_value; }
        public override bool Equals(object obj) { return obj is ushort && ((ushort)obj) == m_value; }
        public bool Equals(ushort obj) { return obj == m_value; }
        public int CompareTo(ushort value) { return m_value - value; }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((ushort)obj); }
    }

    public struct Int32 : IComparable, IComparable<int>, IEquatable<int>, IFormattable
    {
        private int m_value;
        public const int MaxValue = 0x7fffffff;
        public const int MinValue = unchecked((int)0x80000000);
        public override string ToString() { return RT.FormatInt32(m_value); }
        public string ToString(string format) { return Number.FormatInt64(m_value, format, 32); }
        public string ToString(IFormatProvider provider) { return RT.FormatInt32(m_value); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return m_value; }
        public override bool Equals(object obj) { return obj is int && ((int)obj) == m_value; }
        public bool Equals(int obj) { return obj == m_value; }
        public int CompareTo(int value) { return m_value < value ? -1 : (m_value > value ? 1 : 0); }
        public int CompareTo(object obj) { if (obj == null) return 1; if (!(obj is int)) throw new ArgumentException("Object must be of type Int32."); return CompareTo((int)obj); }
        public static int Parse(string s)
        {
            long v = Number.ParseInt64(s);
            if (v < MinValue || v > MaxValue) throw new OverflowException("Value was either too large or too small for an Int32.");
            return (int)v;
        }
        public static bool TryParse(string s, out int result)
        {
            long v;
            if (Number.TryParseInt64(s, out v) && v >= MinValue && v <= MaxValue) { result = (int)v; return true; }
            result = 0;
            return false;
        }
    }

    public struct UInt32 : IComparable, IComparable<uint>, IEquatable<uint>, IFormattable
    {
        private uint m_value;
        public const uint MaxValue = 0xffffffff;
        public const uint MinValue = 0;
        public override string ToString() { return RT.FormatUInt32(m_value); }
        public string ToString(string format) { return Number.FormatUInt64(m_value, format); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return (int)m_value; }
        public override bool Equals(object obj) { return obj is uint && ((uint)obj) == m_value; }
        public bool Equals(uint obj) { return obj == m_value; }
        public int CompareTo(uint value) { return m_value < value ? -1 : (m_value > value ? 1 : 0); }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((uint)obj); }
    }

    public struct Int64 : IComparable, IComparable<long>, IEquatable<long>, IFormattable
    {
        private long m_value;
        public const long MaxValue = 0x7fffffffffffffffL;
        public const long MinValue = unchecked((long)0x8000000000000000L);
        public override string ToString() { return RT.FormatInt64(m_value); }
        public string ToString(string format) { return Number.FormatInt64(m_value, format, 64); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return (int)m_value ^ (int)(m_value >> 32); }
        public override bool Equals(object obj) { return obj is long && ((long)obj) == m_value; }
        public bool Equals(long obj) { return obj == m_value; }
        public int CompareTo(long value) { return m_value < value ? -1 : (m_value > value ? 1 : 0); }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((long)obj); }
        public static long Parse(string s) { return Number.ParseInt64(s); }
    }

    public struct UInt64 : IComparable, IComparable<ulong>, IEquatable<ulong>, IFormattable
    {
        private ulong m_value;
        public const ulong MaxValue = 0xffffffffffffffffUL;
        public const ulong MinValue = 0;
        public override string ToString() { return RT.FormatUInt64(m_value); }
        public string ToString(string format) { return Number.FormatUInt64(m_value, format); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { return (int)m_value ^ (int)(m_value >> 32); }
        public override bool Equals(object obj) { return obj is ulong && ((ulong)obj) == m_value; }
        public bool Equals(ulong obj) { return obj == m_value; }
        public int CompareTo(ulong value) { return m_value < value ? -1 : (m_value > value ? 1 : 0); }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((ulong)obj); }
    }

    public struct Single : IComparable, IComparable<float>, IEquatable<float>, IFormattable
    {
        private float m_value;
        public const float MaxValue = 3.40282347E+38f;
        public const float MinValue = -3.40282347E+38f;
        public const float Epsilon = 1.401298E-45f;
        public const float PositiveInfinity = 1.0f / 0.0f;
        public const float NegativeInfinity = -1.0f / 0.0f;
        public const float NaN = 0.0f / 0.0f;
        public override string ToString() { return RT.FormatSingle(m_value); }
        public string ToString(string format) { return Number.FormatDouble(m_value, format, true); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { double d = m_value; long b = (long)(d * 4096.0); return (int)b ^ (int)(b >> 32); }
        public override bool Equals(object obj) { if (!(obj is float)) return false; float f = (float)obj; return f == m_value || (f != f && m_value != m_value); }
        public bool Equals(float obj) { return obj == m_value || (obj != obj && m_value != m_value); }
        public int CompareTo(float value)
        {
            if (m_value < value) return -1;
            if (m_value > value) return 1;
            if (m_value == value) return 0;
            if (m_value != m_value) return value != value ? 0 : -1;
            return 1;
        }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((float)obj); }
        public static bool IsNaN(float f) { return f != f; }
        public static bool IsInfinity(float f) { return f == PositiveInfinity || f == NegativeInfinity; }
        public static bool IsPositiveInfinity(float f) { return f == PositiveInfinity; }
        public static bool IsNegativeInfinity(float f) { return f == NegativeInfinity; }
        public static float Parse(string s) { return (float)Double.Parse(s); }
    }

    public struct Double : IComparable, IComparable<double>, IEquatable<double>, IFormattable
    {
        private double m_value;
        public const double MaxValue = 1.7976931348623157E+308;
        public const double MinValue = -1.7976931348623157E+308;
        public const double Epsilon = 4.9406564584124654E-324;
        public const double PositiveInfinity = 1.0 / 0.0;
        public const double NegativeInfinity = -1.0 / 0.0;
        public const double NaN = 0.0 / 0.0;
        public override string ToString() { return RT.FormatDouble(m_value); }
        public string ToString(string format) { return Number.FormatDouble(m_value, format, false); }
        public string ToString(string format, IFormatProvider provider) { return ToString(format); }
        public override int GetHashCode() { long b = (long)(m_value * 4096.0); return (int)b ^ (int)(b >> 32); }
        public override bool Equals(object obj) { if (!(obj is double)) return false; double d = (double)obj; return d == m_value || (d != d && m_value != m_value); }
        public bool Equals(double obj) { return obj == m_value || (obj != obj && m_value != m_value); }
        public int CompareTo(double value)
        {
            if (m_value < value) return -1;
            if (m_value > value) return 1;
            if (m_value == value) return 0;
            if (m_value != m_value) return value != value ? 0 : -1;
            return 1;
        }
        public int CompareTo(object obj) { if (obj == null) return 1; return CompareTo((double)obj); }
        public static bool IsNaN(double d) { return d != d; }
        public static bool IsInfinity(double d) { return d == PositiveInfinity || d == NegativeInfinity; }
        public static bool IsPositiveInfinity(double d) { return d == PositiveInfinity; }
        public static bool IsNegativeInfinity(double d) { return d == NegativeInfinity; }
        public static double Parse(string s)
        {
            if (s == null) throw new ArgumentNullException("s");
            bool ok;
            double d = RT.ParseDouble(s, out ok);
            if (!ok) throw new FormatException("The input string '" + s + "' was not in a correct format.");
            return d;
        }
    }

    public unsafe struct IntPtr : IEquatable<IntPtr>
    {
        private void* m_value;
        public static readonly IntPtr Zero;
        public IntPtr(int value) { m_value = (void*)value; }
        public IntPtr(long value) { m_value = (void*)value; }
        public int ToInt32() { return (int)m_value; }
        public long ToInt64() { return (long)m_value; }
        public static int Size { get { return sizeof(void*); } }
        public static bool operator ==(IntPtr a, IntPtr b) { return a.m_value == b.m_value; }
        public static bool operator !=(IntPtr a, IntPtr b) { return a.m_value != b.m_value; }
        public bool Equals(IntPtr other) { return m_value == other.m_value; }
        public override bool Equals(object obj) { return obj is IntPtr && ((IntPtr)obj).m_value == m_value; }
        public override int GetHashCode() { long v = (long)m_value; return (int)v ^ (int)(v >> 32); }
    }

    public unsafe struct UIntPtr
    {
        private void* m_value;
    }

    // Formatting and parsing helpers for the invariant culture.
    internal static class Number
    {
        static char Spec(string format, out int precision)
        {
            precision = -1;
            if (format == null || format.Length == 0) return 'G';
            char c = format[0];
            if (format.Length > 1)
            {
                int p = 0;
                for (int i = 1; i < format.Length; i++)
                {
                    char d = format[i];
                    if (d < '0' || d > '9') return '\0';
                    p = p * 10 + (d - '0');
                }
                precision = p;
            }
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) return c;
            return '\0';
        }

        internal static string FormatInt64(long v, string format, int bits)
        {
            int prec;
            char c = Spec(format, out prec);
            switch (c)
            {
                case 'G': case 'g':
                    if (prec <= 0) return RT.FormatInt64(v);
                    break;
                case 'D': case 'd':
                    {
                        string s = RT.FormatUInt64(v < 0 ? (ulong)(-v) : (ulong)v);
                        if (prec > s.Length) s = new string('0', prec - s.Length) + s;
                        return v < 0 ? "-" + s : s;
                    }
                case 'X': case 'x':
                    {
                        ulong u = (ulong)v;
                        if (bits < 64) u &= (1UL << bits) - 1;
                        return RT.FormatHex(u, prec < 0 ? 0 : prec, c == 'X');
                    }
                case 'N': case 'n': return RT.FormatFixed(v, prec < 0 ? 2 : prec, true);
                case 'F': case 'f': return RT.FormatFixed(v, prec < 0 ? 2 : prec, false);
            }
            return Custom(v, format);
        }

        internal static string FormatUInt64(ulong v, string format)
        {
            int prec;
            char c = Spec(format, out prec);
            switch (c)
            {
                case 'G': case 'g':
                    if (prec <= 0) return RT.FormatUInt64(v);
                    break;
                case 'D': case 'd':
                    {
                        string s = RT.FormatUInt64(v);
                        if (prec > s.Length) s = new string('0', prec - s.Length) + s;
                        return s;
                    }
                case 'X': case 'x': return RT.FormatHex(v, prec < 0 ? 0 : prec, c == 'X');
                case 'N': case 'n': return RT.FormatFixed(v, prec < 0 ? 2 : prec, true);
                case 'F': case 'f': return RT.FormatFixed(v, prec < 0 ? 2 : prec, false);
            }
            return Custom(v, format);
        }

        internal static string FormatDouble(double v, string format, bool single)
        {
            int prec;
            char c = Spec(format, out prec);
            if (v != v) return "NaN";
            if (v == double.PositiveInfinity) return "Infinity";
            if (v == double.NegativeInfinity) return "-Infinity";
            switch (c)
            {
                case 'G': case 'g': case 'R': case 'r':
                    if (prec <= 0 || c == 'R' || c == 'r') return single ? RT.FormatSingle((float)v) : RT.FormatDouble(v);
                    break;
                case 'N': case 'n': return RT.FormatFixed(v, prec < 0 ? 2 : prec, true);
                case 'F': case 'f': return RT.FormatFixed(v, prec < 0 ? 2 : prec, false);
                case 'P': case 'p': return RT.FormatFixed(v * 100, prec < 0 ? 2 : prec, true) + " %";
            }
            return Custom(v, format);
        }

        // Custom numeric formats: only the common "0", "0.00", "#,##0.0#", "0.###" shapes.
        static string Custom(double v, string format)
        {
            if (format == null) throw new FormatException("Format specifier was invalid.");
            int dot = format.IndexOf('.');
            bool group = format.IndexOf(',') >= 0 && (dot < 0 || format.IndexOf(',') < dot);
            int required = 0, optional = 0;
            if (dot >= 0)
            {
                for (int i = dot + 1; i < format.Length; i++)
                {
                    if (format[i] == '0') { required += 1 + optional; optional = 0; }
                    else if (format[i] == '#') optional++;
                    else throw new FormatException("Format specifier was invalid.");
                }
            }
            for (int i = 0; i < (dot < 0 ? format.Length : dot); i++)
                if (format[i] != '0' && format[i] != '#' && format[i] != ',') throw new FormatException("Format specifier was invalid.");
            string s = RT.FormatFixed(v, required + optional, group);
            if (optional > 0)
            {
                int end = s.Length, keep = s.Length - optional;
                while (end > keep && s[end - 1] == '0') end--;
                if (end < s.Length) s = s.Substring(0, end);
                if (s[s.Length - 1] == '.') s = s.Substring(0, s.Length - 1);
            }
            return s;
        }

        internal static bool TryParseInt64(string s, out long result)
        {
            result = 0;
            if ((object)s == null) return false;
            int i = 0, n = s.Length;
            while (i < n && char.IsWhiteSpace(s[i])) i++;
            while (n > i && char.IsWhiteSpace(s[n - 1])) n--;
            bool neg = false;
            if (i < n && (s[i] == '-' || s[i] == '+')) { neg = s[i] == '-'; i++; }
            if (i >= n) return false;
            ulong acc = 0;
            for (; i < n; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9') return false;
                ulong next = acc * 10 + (ulong)(c - '0');
                if (acc > 922337203685477580UL || next > (neg ? 9223372036854775808UL : 9223372036854775807UL)) return false;
                acc = next;
            }
            result = neg ? (long)(0 - acc) : (long)acc;
            return true;
        }

        internal static long ParseInt64(string s)
        {
            if ((object)s == null) throw new ArgumentNullException("s");
            long v;
            if (!TryParseInt64(s, out v)) throw new FormatException("The input string '" + s + "' was not in a correct format.");
            return v;
        }
    }

    public static class Convert
    {
        public static int ToInt32(string value) { return value == null ? 0 : int.Parse(value); }
        public static int ToInt32(double value) { return (int)Math.Round(value); }
        public static int ToInt32(float value) { return (int)Math.Round(value); }
        public static int ToInt32(bool value) { return value ? 1 : 0; }
        public static float ToSingle(string value) { return value == null ? 0f : float.Parse(value); }
        public static double ToDouble(string value) { return value == null ? 0.0 : double.Parse(value); }
        public static string ToString(int value) { return value.ToString(); }
        public static bool ToBoolean(string value) { return value == null ? false : bool.Parse(value); }
    }
}
