// System.Text.StringBuilder and the C# 10 interpolated string handler.
using Cil2C.Runtime;

namespace System.Text
{
    public sealed class StringBuilder
    {
        private char[] chars;
        private int length;

        public StringBuilder() { chars = new char[16]; }
        public StringBuilder(int capacity) { chars = new char[capacity > 0 ? capacity : 16]; }
        public StringBuilder(string value) : this(value, 16) { }
        public StringBuilder(string value, int capacity)
        {
            int n = (object)value == null ? 0 : value.Length;
            chars = new char[n > capacity ? n : (capacity > 0 ? capacity : 16)];
            if (n > 0) Append(value);
        }

        public int Length
        {
            get { return length; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException("value", "Length cannot be less than zero.");
                Ensure(value);
                for (int i = length; i < value; i++) chars[i] = '\0';
                length = value;
            }
        }
        public int Capacity { get { return chars.Length; } }

        [System.Runtime.CompilerServices.IndexerName("Chars")]
        public char this[int index]
        {
            get
            {
                if ((uint)index >= (uint)length) throw new IndexOutOfRangeException();
                return chars[index];
            }
            set
            {
                if ((uint)index >= (uint)length) throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
                chars[index] = value;
            }
        }

        private void Ensure(int needed)
        {
            if (needed <= chars.Length) return;
            int n = chars.Length * 2;
            if (n < needed) n = needed;
            char[] c = new char[n];
            Array.Copy(chars, 0, c, 0, length);
            chars = c;
        }

        public StringBuilder Append(string value)
        {
            if ((object)value == null) return this;
            int n = value.Length;
            Ensure(length + n);
            for (int i = 0; i < n; i++) chars[length + i] = value[i];
            length += n;
            return this;
        }
        public StringBuilder Append(string value, int startIndex, int count)
        {
            if ((object)value == null) { if (startIndex == 0 && count == 0) return this; throw new ArgumentNullException("value"); }
            if (startIndex < 0 || count < 0 || startIndex > value.Length - count) throw new ArgumentOutOfRangeException("startIndex");
            Ensure(length + count);
            for (int i = 0; i < count; i++) chars[length + i] = value[startIndex + i];
            length += count;
            return this;
        }
        public StringBuilder Append(char value)
        {
            Ensure(length + 1);
            chars[length++] = value;
            return this;
        }
        public StringBuilder Append(char value, int repeatCount)
        {
            if (repeatCount < 0) throw new ArgumentOutOfRangeException("repeatCount");
            Ensure(length + repeatCount);
            for (int i = 0; i < repeatCount; i++) chars[length++] = value;
            return this;
        }
        public StringBuilder Append(char[] value)
        {
            if (value == null) return this;
            Ensure(length + value.Length);
            for (int i = 0; i < value.Length; i++) chars[length++] = value[i];
            return this;
        }
        public StringBuilder Append(StringBuilder value)
        {
            if (value == null) return this;
            Ensure(length + value.length);
            for (int i = 0; i < value.length; i++) chars[length++] = value.chars[i];
            return this;
        }
        public StringBuilder Append(object value) { return value == null ? this : Append(value.ToString()); }
        public StringBuilder Append(bool value) { return Append(value ? "True" : "False"); }
        public StringBuilder Append(int value) { return Append(RT.FormatInt32(value)); }
        public StringBuilder Append(uint value) { return Append(RT.FormatUInt32(value)); }
        public StringBuilder Append(long value) { return Append(RT.FormatInt64(value)); }
        public StringBuilder Append(ulong value) { return Append(RT.FormatUInt64(value)); }
        public StringBuilder Append(float value) { return Append(RT.FormatSingle(value)); }
        public StringBuilder Append(double value) { return Append(RT.FormatDouble(value)); }
        public StringBuilder Append(short value) { return Append(RT.FormatInt32(value)); }
        public StringBuilder Append(byte value) { return Append(RT.FormatInt32(value)); }
        public StringBuilder AppendLine() { return Append('\n'); }
        public StringBuilder AppendLine(string value) { Append(value); return Append('\n'); }
        public StringBuilder AppendFormat(string format, object arg0) { return Append(string.Format(format, arg0)); }
        public StringBuilder AppendFormat(string format, object arg0, object arg1) { return Append(string.Format(format, arg0, arg1)); }
        public StringBuilder AppendFormat(string format, params object[] args) { return Append(string.Format(format, args)); }

        public StringBuilder Insert(int index, string value)
        {
            if ((uint)index > (uint)length) throw new ArgumentOutOfRangeException("index");
            if ((object)value == null || value.Length == 0) return this;
            int n = value.Length;
            Ensure(length + n);
            Array.Copy(chars, index, chars, index + n, length - index);
            for (int i = 0; i < n; i++) chars[index + i] = value[i];
            length += n;
            return this;
        }
        public StringBuilder Insert(int index, char value) { return Insert(index, value.ToString()); }
        public StringBuilder Insert(int index, int value) { return Insert(index, value.ToString()); }
        public StringBuilder Remove(int startIndex, int length)
        {
            if (startIndex < 0 || length < 0 || startIndex > this.length - length) throw new ArgumentOutOfRangeException("startIndex");
            Array.Copy(chars, startIndex + length, chars, startIndex, this.length - startIndex - length);
            this.length -= length;
            return this;
        }
        public StringBuilder Clear() { length = 0; return this; }
        public StringBuilder Replace(char oldChar, char newChar)
        {
            for (int i = 0; i < length; i++) if (chars[i] == oldChar) chars[i] = newChar;
            return this;
        }
        public StringBuilder Replace(string oldValue, string newValue)
        {
            string s = ToString().Replace(oldValue, newValue);
            length = 0;
            return Append(s);
        }
        public bool Equals(StringBuilder sb)
        {
            if (sb == null || sb.length != length) return false;
            for (int i = 0; i < length; i++) if (sb.chars[i] != chars[i]) return false;
            return true;
        }
        public override string ToString() { return new string(chars, 0, length); }
        public string ToString(int startIndex, int length) { return new string(chars, startIndex, length); }
    }
}

namespace System.Runtime.CompilerServices
{
    // Target of C# 10+ string interpolation ($"..."). In .NET this is a ref struct over a
    // pooled buffer; here it wraps a StringBuilder. cil2c binds the program's calls by name.
    public struct DefaultInterpolatedStringHandler
    {
        private System.Text.StringBuilder sb;

        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount) { sb = new System.Text.StringBuilder(literalLength + formattedCount * 8); }
        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount, IFormatProvider provider) : this(literalLength, formattedCount) { }

        public void AppendLiteral(string value) { sb.Append(value); }
        public void AppendFormatted(string value) { sb.Append(value); }
        public void AppendFormatted(string value, int alignment = 0, string format = null) { Pad(value, alignment); }
        public void AppendFormatted(object value, int alignment = 0, string format = null) { AppendFormatted<object>(value, alignment, format); }
        public void AppendFormatted<T>(T value)
        {
            if (value != null) sb.Append(value.ToString());
        }
        public void AppendFormatted<T>(T value, string format)
        {
            if (value == null) return;
            if (format != null && value is IFormattable) sb.Append(((IFormattable)value).ToString(format, null));
            else sb.Append(value.ToString());
        }
        public void AppendFormatted<T>(T value, int alignment)
        {
            Pad(value == null ? "" : value.ToString(), alignment);
        }
        public void AppendFormatted<T>(T value, int alignment, string format)
        {
            string s;
            if (value == null) s = "";
            else if (format != null && value is IFormattable) s = ((IFormattable)value).ToString(format, null);
            else s = value.ToString();
            Pad(s, alignment);
        }
        private void Pad(string s, int alignment)
        {
            if ((object)s == null) s = "";
            int pad = (alignment < 0 ? -alignment : alignment) - s.Length;
            if (alignment > 0 && pad > 0) sb.Append(' ', pad);
            sb.Append(s);
            if (alignment < 0 && pad > 0) sb.Append(' ', pad);
        }
        public override string ToString() { return sb.ToString(); }
        public string ToStringAndClear() { string s = sb.ToString(); sb = null; return s; }
    }
}
