// System.String. The object layout (length + inline UTF-16 chars) is owned by the C
// runtime (cil_string in runtime/cil_runtime.h); the two fields below exist so that
// the layout is visible in metadata. cil2c maps `newobj String::.ctor(args)` to a
// call of the static `String.Ctor(args)` with the same parameters.
// Comparisons are ordinal and case mapping is ASCII-only (invariant culture subset).
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Cil2C.Runtime;

namespace System
{
    public enum StringSplitOptions { None = 0, RemoveEmptyEntries = 1, TrimEntries = 2 }
    public enum StringComparison { CurrentCulture = 0, CurrentCultureIgnoreCase = 1, InvariantCulture = 2, InvariantCultureIgnoreCase = 3, Ordinal = 4, OrdinalIgnoreCase = 5 }

    public sealed class String : IComparable, IComparable<string>, IEquatable<string>, IEnumerable<char>
    {
        private int _length;
        private char _firstChar;

        public static readonly string Empty = "";

        public extern String(char[] value);
        public extern String(char[] value, int startIndex, int length);
        public extern String(char c, int count);

        private static string Ctor(char[] value) { return value == null ? "" : RT.NewStringFromChars(value, 0, value.Length); }
        private static string Ctor(char[] value, int startIndex, int length)
        {
            if (value == null) throw new ArgumentNullException("value");
            if (startIndex < 0 || length < 0 || startIndex > value.Length - length) throw new ArgumentOutOfRangeException("startIndex");
            return RT.NewStringFromChars(value, startIndex, length);
        }
        private static string Ctor(char c, int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException("count");
            return RT.NewStringFill(c, count);
        }

        public int Length { get { return _length; } }

        [IndexerName("Chars")]
        public extern char this[int index] { [RuntimeImport("cil_string_get_chars")] get; }

        // ---- concatenation
        public static string Concat(string str0, string str1) { return RT.Concat2(str0, str1); }
        public static string Concat(string str0, string str1, string str2) { return RT.Concat3(str0, str1, str2); }
        public static string Concat(string str0, string str1, string str2, string str3) { return RT.Concat4(str0, str1, str2, str3); }
        public static string Concat(params string[] values)
        {
            if (values == null) throw new ArgumentNullException("values");
            return RT.ConcatArray(values);
        }
        public static string Concat(object arg0) { return arg0 == null ? "" : arg0.ToString(); }
        public static string Concat(object arg0, object arg1)
        {
            return RT.Concat2(arg0 == null ? null : arg0.ToString(), arg1 == null ? null : arg1.ToString());
        }
        public static string Concat(object arg0, object arg1, object arg2)
        {
            return RT.Concat3(arg0 == null ? null : arg0.ToString(), arg1 == null ? null : arg1.ToString(), arg2 == null ? null : arg2.ToString());
        }
        public static string Concat(params object[] args)
        {
            if (args == null) throw new ArgumentNullException("args");
            string[] s = new string[args.Length];
            for (int i = 0; i < args.Length; i++) s[i] = args[i] == null ? null : args[i].ToString();
            return RT.ConcatArray(s);
        }
        // Roslyn lowers `string + char` to these when the target framework has them.
        public static unsafe string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1)
        {
            return RT.ConcatChars((char*)str0._pointer, str0._length, (char*)str1._pointer, str1._length, null, 0, null, 0);
        }
        public static unsafe string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1, ReadOnlySpan<char> str2)
        {
            return RT.ConcatChars((char*)str0._pointer, str0._length, (char*)str1._pointer, str1._length, (char*)str2._pointer, str2._length, null, 0);
        }
        public static unsafe string Concat(ReadOnlySpan<char> str0, ReadOnlySpan<char> str1, ReadOnlySpan<char> str2, ReadOnlySpan<char> str3)
        {
            return RT.ConcatChars((char*)str0._pointer, str0._length, (char*)str1._pointer, str1._length, (char*)str2._pointer, str2._length, (char*)str3._pointer, str3._length);
        }
        public static unsafe implicit operator ReadOnlySpan<char>(string value)
        {
            ReadOnlySpan<char> s = default(ReadOnlySpan<char>);
            if ((object)value != null && value._length > 0)
            {
                fixed (char* p = &value._firstChar) { s._pointer = p; }
                s._length = value._length;
            }
            return s;
        }
        public ReadOnlySpan<char> AsSpan() { return this; }

        public static string Concat(IEnumerable<string> values)
        {
            var sb = new StringBuilder();
            foreach (var v in values) sb.Append(v);
            return sb.ToString();
        }

        // ---- equality and comparison (ordinal)
        public static bool operator ==(string a, string b) { return Equals(a, b); }
        public static bool operator !=(string a, string b) { return !Equals(a, b); }

        public static bool Equals(string a, string b)
        {
            if ((object)a == (object)b) return true;
            if ((object)a == null || (object)b == null) return false;
            return RT.StringEquals(a, b);
        }
        public static bool Equals(string a, string b, StringComparison comparisonType)
        {
            if (comparisonType == StringComparison.OrdinalIgnoreCase || comparisonType == StringComparison.CurrentCultureIgnoreCase || comparisonType == StringComparison.InvariantCultureIgnoreCase)
            {
                if ((object)a == (object)b) return true;
                if ((object)a == null || (object)b == null || a._length != b._length) return false;
                for (int i = 0; i < a._length; i++) if (char.ToLower(a[i]) != char.ToLower(b[i])) return false;
                return true;
            }
            return Equals(a, b);
        }
        public bool Equals(string value) { return Equals(this, value); }
        public bool Equals(string value, StringComparison comparisonType) { return Equals(this, value, comparisonType); }
        public override bool Equals(object obj)
        {
            string s = obj as string;
            return (object)s != null && RT.StringEquals(this, s);
        }
        public override int GetHashCode() { return RT.StringHash(this); }
        public override string ToString() { return this; }
        public static int CompareOrdinal(string strA, string strB)
        {
            if ((object)strA == (object)strB) return 0;
            if ((object)strA == null) return -1;
            if ((object)strB == null) return 1;
            return RT.CompareOrdinal(strA, strB);
        }
        public static int Compare(string strA, string strB) { int c = CompareOrdinal(strA, strB); return c < 0 ? -1 : (c > 0 ? 1 : 0); }
        public int CompareTo(string strB) { return Compare(this, strB); }
        public int CompareTo(object value) { return Compare(this, (string)value); }

        public static bool IsNullOrEmpty(string value) { return (object)value == null || value._length == 0; }
        public static bool IsNullOrWhiteSpace(string value)
        {
            if ((object)value == null) return true;
            for (int i = 0; i < value._length; i++) if (!char.IsWhiteSpace(value[i])) return false;
            return true;
        }

        // ---- searching
        public string Substring(int startIndex) { return Substring(startIndex, _length - startIndex); }
        public string Substring(int startIndex, int length)
        {
            if (startIndex < 0 || startIndex > _length) throw new ArgumentOutOfRangeException("startIndex", "startIndex cannot be larger than length of string.");
            if (length < 0 || startIndex > _length - length) throw new ArgumentOutOfRangeException("length", "Index and length must refer to a location within the string.");
            if (startIndex == 0 && length == _length) return this;
            return RT.Substring(this, startIndex, length);
        }

        public int IndexOf(char value) { return IndexOf(value, 0); }
        public int IndexOf(char value, int startIndex)
        {
            if (startIndex < 0 || startIndex > _length) throw new ArgumentOutOfRangeException("startIndex");
            for (int i = startIndex; i < _length; i++) if (this[i] == value) return i;
            return -1;
        }
        public int IndexOf(string value) { return IndexOf(value, 0); }
        public int IndexOf(string value, int startIndex)
        {
            if ((object)value == null) throw new ArgumentNullException("value");
            if (startIndex < 0 || startIndex > _length) throw new ArgumentOutOfRangeException("startIndex");
            for (int i = startIndex; i + value._length <= _length; i++)
            {
                int j = 0;
                while (j < value._length && this[i + j] == value[j]) j++;
                if (j == value._length) return i;
            }
            return -1;
        }
        public int IndexOfAny(char[] anyOf)
        {
            for (int i = 0; i < _length; i++)
                for (int k = 0; k < anyOf.Length; k++) if (this[i] == anyOf[k]) return i;
            return -1;
        }
        public int LastIndexOf(char value)
        {
            for (int i = _length - 1; i >= 0; i--) if (this[i] == value) return i;
            return -1;
        }
        public int LastIndexOf(string value)
        {
            if ((object)value == null) throw new ArgumentNullException("value");
            for (int i = _length - value._length; i >= 0; i--)
            {
                int j = 0;
                while (j < value._length && this[i + j] == value[j]) j++;
                if (j == value._length) return i;
            }
            return -1;
        }
        public bool Contains(string value) { return IndexOf(value) >= 0; }
        public bool Contains(char value) { return IndexOf(value) >= 0; }
        public bool StartsWith(string value)
        {
            if ((object)value == null) throw new ArgumentNullException("value");
            if (value._length > _length) return false;
            for (int i = 0; i < value._length; i++) if (this[i] != value[i]) return false;
            return true;
        }
        public bool StartsWith(char value) { return _length > 0 && this[0] == value; }
        public bool EndsWith(string value)
        {
            if ((object)value == null) throw new ArgumentNullException("value");
            int off = _length - value._length;
            if (off < 0) return false;
            for (int i = 0; i < value._length; i++) if (this[off + i] != value[i]) return false;
            return true;
        }
        public bool EndsWith(char value) { return _length > 0 && this[_length - 1] == value; }

        // ---- transformation
        public char[] ToCharArray()
        {
            char[] r = new char[_length];
            for (int i = 0; i < _length; i++) r[i] = this[i];
            return r;
        }
        public string ToUpperInvariant()
        {
            char[] r = new char[_length];
            for (int i = 0; i < _length; i++) r[i] = char.ToUpper(this[i]);
            return new string(r);
        }
        public string ToLowerInvariant()
        {
            char[] r = new char[_length];
            for (int i = 0; i < _length; i++) r[i] = char.ToLower(this[i]);
            return new string(r);
        }
        public string ToUpper() { return ToUpperInvariant(); }
        public string ToLower() { return ToLowerInvariant(); }

        public string Replace(char oldChar, char newChar)
        {
            if (IndexOf(oldChar) < 0) return this;
            char[] r = ToCharArray();
            for (int i = 0; i < r.Length; i++) if (r[i] == oldChar) r[i] = newChar;
            return new string(r);
        }
        public string Replace(string oldValue, string newValue)
        {
            if ((object)oldValue == null) throw new ArgumentNullException("oldValue");
            if (oldValue._length == 0) throw new ArgumentException("String cannot be of zero length.", "oldValue");
            int at = IndexOf(oldValue);
            if (at < 0) return this;
            var sb = new StringBuilder();
            int start = 0;
            while (at >= 0)
            {
                sb.Append(this, start, at - start);
                sb.Append(newValue);
                start = at + oldValue._length;
                at = IndexOf(oldValue, start);
            }
            sb.Append(this, start, _length - start);
            return sb.ToString();
        }
        public string Insert(int startIndex, string value)
        {
            if ((object)value == null) throw new ArgumentNullException("value");
            if (startIndex < 0 || startIndex > _length) throw new ArgumentOutOfRangeException("startIndex");
            return RT.Concat3(Substring(0, startIndex), value, Substring(startIndex));
        }
        public string Remove(int startIndex) { return Substring(0, startIndex); }
        public string Remove(int startIndex, int count) { return RT.Concat2(Substring(0, startIndex), Substring(startIndex + count)); }
        public string PadLeft(int totalWidth) { return PadLeft(totalWidth, ' '); }
        public string PadLeft(int totalWidth, char paddingChar)
        {
            if (totalWidth < 0) throw new ArgumentOutOfRangeException("totalWidth");
            return totalWidth <= _length ? this : RT.Concat2(new string(paddingChar, totalWidth - _length), this);
        }
        public string PadRight(int totalWidth) { return PadRight(totalWidth, ' '); }
        public string PadRight(int totalWidth, char paddingChar)
        {
            if (totalWidth < 0) throw new ArgumentOutOfRangeException("totalWidth");
            return totalWidth <= _length ? this : RT.Concat2(this, new string(paddingChar, totalWidth - _length));
        }
        public string Trim() { return TrimCore(true, true, null); }
        public string Trim(params char[] trimChars) { return TrimCore(true, true, trimChars); }
        public string Trim(char trimChar) { return TrimCore(true, true, new char[] { trimChar }); }
        public string TrimStart() { return TrimCore(true, false, null); }
        public string TrimEnd() { return TrimCore(false, true, null); }
        public string TrimStart(char trimChar) { return TrimCore(true, false, new char[] { trimChar }); }
        public string TrimEnd(char trimChar) { return TrimCore(false, true, new char[] { trimChar }); }
        public string TrimStart(params char[] trimChars) { return TrimCore(true, false, trimChars); }
        public string TrimEnd(params char[] trimChars) { return TrimCore(false, true, trimChars); }
        private bool IsTrim(char c, char[] set)
        {
            if (set == null || set.Length == 0) return char.IsWhiteSpace(c);
            for (int i = 0; i < set.Length; i++) if (set[i] == c) return true;
            return false;
        }
        private string TrimCore(bool start, bool end, char[] set)
        {
            int s = 0, e = _length;
            if (start) while (s < e && IsTrim(this[s], set)) s++;
            if (end) while (e > s && IsTrim(this[e - 1], set)) e--;
            return Substring(s, e - s);
        }

        public string[] Split(params char[] separator) { return SplitCore(separator, int.MaxValue, StringSplitOptions.None); }
        public string[] Split(char separator, StringSplitOptions options = StringSplitOptions.None) { return SplitCore(new char[] { separator }, int.MaxValue, options); }
        public string[] Split(char[] separator, StringSplitOptions options) { return SplitCore(separator, int.MaxValue, options); }
        public string[] Split(char[] separator, int count) { return SplitCore(separator, count, StringSplitOptions.None); }
        private string[] SplitCore(char[] separator, int count, StringSplitOptions options)
        {
            var parts = new List<string>();
            int start = 0;
            bool removeEmpty = (options & StringSplitOptions.RemoveEmptyEntries) != 0;
            bool trim = (options & StringSplitOptions.TrimEntries) != 0;
            for (int i = 0; i <= _length; i++)
            {
                bool atEnd = i == _length;
                if (!atEnd && (parts.Count < count - 1) && IsTrim(this[i], separator == null || separator.Length == 0 ? null : separator))
                {
                    Add(parts, Substring(start, i - start), removeEmpty, trim);
                    start = i + 1;
                }
                else if (atEnd)
                {
                    Add(parts, Substring(start, _length - start), removeEmpty, trim);
                }
            }
            return parts.ToArray();
        }
        private static void Add(List<string> parts, string s, bool removeEmpty, bool trim)
        {
            if (trim) s = s.Trim();
            if (removeEmpty && s.Length == 0) return;
            parts.Add(s);
        }

        public static string Join(string separator, params string[] value)
        {
            if (value == null) throw new ArgumentNullException("value");
            var sb = new StringBuilder();
            for (int i = 0; i < value.Length; i++) { if (i > 0) sb.Append(separator); sb.Append(value[i]); }
            return sb.ToString();
        }
        public static string Join(string separator, params object[] values)
        {
            if (values == null) throw new ArgumentNullException("values");
            var sb = new StringBuilder();
            for (int i = 0; i < values.Length; i++) { if (i > 0) sb.Append(separator); if (values[i] != null) sb.Append(values[i].ToString()); }
            return sb.ToString();
        }
        public static string Join(string separator, IEnumerable<string> values)
        {
            var sb = new StringBuilder();
            bool first = true;
            foreach (var v in values) { if (!first) sb.Append(separator); first = false; sb.Append(v); }
            return sb.ToString();
        }
        public static string Join<T>(string separator, IEnumerable<T> values)
        {
            var sb = new StringBuilder();
            bool first = true;
            foreach (var v in values) { if (!first) sb.Append(separator); first = false; if (v != null) sb.Append(v.ToString()); }
            return sb.ToString();
        }

        // ---- composite formatting: {index[,alignment][:format]}
        public static string Format(string format, object arg0) { return FormatCore(format, new object[] { arg0 }); }
        public static string Format(string format, object arg0, object arg1) { return FormatCore(format, new object[] { arg0, arg1 }); }
        public static string Format(string format, object arg0, object arg1, object arg2) { return FormatCore(format, new object[] { arg0, arg1, arg2 }); }
        public static string Format(string format, params object[] args) { return FormatCore(format, args); }
        public static string Format(IFormatProvider provider, string format, params object[] args) { return FormatCore(format, args); }

        private static string FormatCore(string format, object[] args)
        {
            if ((object)format == null) throw new ArgumentNullException("format");
            if (args == null) throw new ArgumentNullException("args");
            var sb = new StringBuilder();
            int i = 0, n = format._length;
            while (i < n)
            {
                char c = format[i++];
                if (c == '{')
                {
                    if (i < n && format[i] == '{') { sb.Append('{'); i++; continue; }
                    int index = 0, digits = 0;
                    while (i < n && format[i] >= '0' && format[i] <= '9') { index = index * 10 + (format[i] - '0'); i++; digits++; }
                    if (digits == 0) throw new FormatException("Input string was not in a correct format.");
                    int align = 0; bool left = false;
                    if (i < n && format[i] == ',')
                    {
                        i++;
                        if (i < n && format[i] == '-') { left = true; i++; }
                        while (i < n && format[i] >= '0' && format[i] <= '9') { align = align * 10 + (format[i] - '0'); i++; }
                    }
                    string fmt = null;
                    if (i < n && format[i] == ':')
                    {
                        int fs = ++i;
                        while (i < n && format[i] != '}') i++;
                        fmt = format.Substring(fs, i - fs);
                    }
                    if (i >= n || format[i] != '}') throw new FormatException("Input string was not in a correct format.");
                    i++;
                    if (index >= args.Length) throw new FormatException("Index (zero based) must be greater than or equal to zero and less than the size of the argument list.");
                    object a = args[index];
                    string s;
                    if (a == null) s = "";
                    else if (fmt != null && a is IFormattable) s = ((IFormattable)a).ToString(fmt, null);
                    else s = a.ToString();
                    if (s == null) s = "";
                    if (!left && s._length < align) sb.Append(' ', align - s._length);
                    sb.Append(s);
                    if (left && s._length < align) sb.Append(' ', align - s._length);
                }
                else if (c == '}')
                {
                    if (i < n && format[i] == '}') { sb.Append('}'); i++; continue; }
                    throw new FormatException("Input string was not in a correct format.");
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ---- enumeration (foreach over a string compiles to the indexer; this is for IEnumerable<char> users)
        public CharEnumerator GetEnumerator() { return new CharEnumerator(this); }
        IEnumerator<char> IEnumerable<char>.GetEnumerator() { return new CharEnumerator(this); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return new CharEnumerator(this); }
    }

    public sealed class CharEnumerator : IEnumerator<char>
    {
        private string str; private int index = -1; private char current;
        internal CharEnumerator(string s) { str = s; }
        public bool MoveNext()
        {
            if (index < str.Length - 1) { index++; current = str[index]; return true; }
            index = str.Length;
            return false;
        }
        public char Current { get { return current; } }
        object System.Collections.IEnumerator.Current { get { return current; } }
        public void Reset() { index = -1; }
        public void Dispose() { }
    }
}
