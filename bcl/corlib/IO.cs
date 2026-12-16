// System.IO subset: Stream, MemoryStream, FileStream (C runtime: runtime/cil_io.c), File,
// Path, BinaryReader/BinaryWriter. Binary I/O is little-endian byte by byte (as .NET), so
// files are identical on the big-endian PS3 and the PC.
using System.Text;
using Cil2C.Runtime;

namespace System.IO
{
    public enum FileMode { CreateNew = 1, Create = 2, Open = 3, OpenOrCreate = 4, Truncate = 5, Append = 6 }
    public enum FileAccess { Read = 1, Write = 2, ReadWrite = 3 }
    public enum SeekOrigin { Begin = 0, Current = 1, End = 2 }

    public class IOException : SystemException
    {
        public IOException() : base("I/O error occurred.") { }
        public IOException(string message) : base(message) { }
    }
    public class EndOfStreamException : IOException
    {
        public EndOfStreamException() : base("Unable to read beyond the end of the stream.") { }
        public EndOfStreamException(string message) : base(message) { }
    }
    public class FileNotFoundException : IOException
    {
        public FileNotFoundException(string message) : base(message) { }
    }

    internal static class IORT
    {
        [RuntimeImport("cil_file_open")] internal static extern int Open(string path, int mode, int access);
        [RuntimeImport("cil_file_read")] internal static extern int Read(int h, byte[] buffer, int offset, int count);
        [RuntimeImport("cil_file_write")] internal static extern int Write(int h, byte[] buffer, int offset, int count);
        [RuntimeImport("cil_file_seek")] internal static extern long Seek(int h, long offset, int origin);
        [RuntimeImport("cil_file_length")] internal static extern long Length(int h);
        [RuntimeImport("cil_file_close")] internal static extern void Close(int h);
        [RuntimeImport("cil_file_exists")] internal static extern bool Exists(string path);
        [RuntimeImport("cil_f32_bits")] internal static extern int SingleToBits(float f);
        [RuntimeImport("cil_f32_from_bits")] internal static extern float BitsToSingle(int b);
        [RuntimeImport("cil_f64_bits")] internal static extern long DoubleToBits(double d);
        [RuntimeImport("cil_f64_from_bits")] internal static extern double BitsToDouble(long b);
    }

    public abstract class Stream : IDisposable
    {
        public abstract bool CanRead { get; }
        public abstract bool CanSeek { get; }
        public abstract bool CanWrite { get; }
        public abstract long Length { get; }
        public abstract long Position { get; set; }
        public abstract int Read(byte[] buffer, int offset, int count);
        public abstract void Write(byte[] buffer, int offset, int count);
        public abstract long Seek(long offset, SeekOrigin origin);
        public abstract void SetLength(long value);
        public virtual void Flush() { }
        public virtual int ReadByte()
        {
            byte[] b = new byte[1];
            return Read(b, 0, 1) == 1 ? b[0] : -1;
        }
        public virtual void WriteByte(byte value) { Write(new byte[] { value }, 0, 1); }
        public virtual void Close() { Dispose(true); }
        public void Dispose() { Close(); }
        protected virtual void Dispose(bool disposing) { }
    }

    public class MemoryStream : Stream
    {
        private byte[] buf; private int length, pos; private bool writable;
        public MemoryStream() { buf = new byte[256]; writable = true; }
        public MemoryStream(byte[] buffer) { buf = buffer; length = buffer.Length; writable = false; }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return writable; } }
        public override long Length { get { return length; } }
        public override long Position { get { return pos; } set { pos = (int)value; } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = length - pos;
            if (n > count) n = count;
            if (n <= 0) return 0;
            Array.Copy(buf, pos, buffer, offset, n);
            pos += n;
            return n;
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!writable) throw new NotSupportedException("Memory stream is not expandable.");
            if (pos + count > buf.Length) { byte[] n = new byte[Math.Max(buf.Length * 2, pos + count)]; Array.Copy(buf, 0, n, 0, length); buf = n; }
            Array.Copy(buffer, offset, buf, pos, count);
            pos += count;
            if (pos > length) length = pos;
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long p = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? pos + offset : length + offset;
            if (p < 0) throw new IOException("An attempt was made to move the position before the beginning of the stream.");
            pos = (int)p;
            return p;
        }
        public override void SetLength(long value) { length = (int)value; if (pos > length) pos = length; }
        public byte[] ToArray() { byte[] r = new byte[length]; Array.Copy(buf, 0, r, 0, length); return r; }
    }

    public class FileStream : Stream
    {
        private int handle; private FileAccess access;
        public FileStream(string path, FileMode mode) : this(path, mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite) { }
        public FileStream(string path, FileMode mode, FileAccess access)
        {
            if (path == null) throw new ArgumentNullException("path");
            handle = IORT.Open(path, (int)mode, (int)access);
            if (handle == -1) throw new FileNotFoundException("Could not find file '" + path + "'.");
            if (handle < 0) throw new IOException("Cannot open file '" + path + "'.");
            this.access = access;
        }
        public override bool CanRead { get { return handle >= 0 && (access & FileAccess.Read) != 0; } }
        public override bool CanSeek { get { return handle >= 0; } }
        public override bool CanWrite { get { return handle >= 0 && (access & FileAccess.Write) != 0; } }
        public override long Length { get { Check(); return IORT.Length(handle); } }
        public override long Position { get { Check(); return IORT.Seek(handle, 0, 1); } set { Check(); IORT.Seek(handle, value, 0); } }
        void Check() { if (handle < 0) throw new ObjectDisposedException(null, "Cannot access a closed file."); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check();
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException("offset");
            return IORT.Read(handle, buffer, offset, count);
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check();
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException("offset");
            if (IORT.Write(handle, buffer, offset, count) != count) throw new IOException("Write failed.");
        }
        public override long Seek(long offset, SeekOrigin origin) { Check(); return IORT.Seek(handle, offset, (int)origin); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { if (handle >= 0) { IORT.Close(handle); handle = -1; } }
    }

    public static class File
    {
        public static FileStream Open(string path, FileMode mode) { return new FileStream(path, mode); }
        public static FileStream Open(string path, FileMode mode, FileAccess access) { return new FileStream(path, mode, access); }
        public static FileStream OpenRead(string path) { return new FileStream(path, FileMode.Open, FileAccess.Read); }
        public static FileStream Create(string path) { return new FileStream(path, FileMode.Create, FileAccess.ReadWrite); }
        public static bool Exists(string path) { return path != null && IORT.Exists(path); }
        public static byte[] ReadAllBytes(string path)
        {
            using (var f = OpenRead(path))
            {
                byte[] r = new byte[(int)f.Length];
                int got = 0;
                while (got < r.Length) { int n = f.Read(r, got, r.Length - got); if (n <= 0) break; got += n; }
                return r;
            }
        }
    }

    public static class Path
    {
        public static readonly char DirectorySeparatorChar = '/';
        static int LastSep(string p) { int a = p.LastIndexOf('/'), b = p.LastIndexOf('\\'); return a > b ? a : b; }
        public static string GetFileName(string path) { if (path == null) return null; return path.Substring(LastSep(path) + 1); }
        public static string GetFileNameWithoutExtension(string path)
        {
            if (path == null) return null;
            string f = GetFileName(path);
            int dot = f.LastIndexOf('.');
            return dot < 0 ? f : f.Substring(0, dot);
        }
        public static string GetExtension(string path)
        {
            if (path == null) return null;
            string f = GetFileName(path);
            int dot = f.LastIndexOf('.');
            return dot < 0 || dot == f.Length - 1 ? "" : f.Substring(dot);
        }
        public static string GetDirectoryName(string path) { if (path == null) return null; int s = LastSep(path); return s < 0 ? "" : path.Substring(0, s); }
        public static string Combine(string a, string b)
        {
            if (a == null || b == null) throw new ArgumentNullException(a == null ? "path1" : "path2");
            if (a.Length == 0) return b;
            if (b.Length == 0) return a;
            if (b[0] == '/' || b[0] == '\\') return b;
            char last = a[a.Length - 1];
            return (last == '/' || last == '\\') ? a + b : a + "/" + b;
        }
    }

    public class BinaryReader : IDisposable
    {
        private Stream s; private byte[] buf = new byte[16];
        public BinaryReader(Stream input) { if (input == null) throw new ArgumentNullException("input"); s = input; }
        public virtual Stream BaseStream { get { return s; } }
        void Fill(int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) throw new EndOfStreamException(); got += r; }
        }
        public virtual void Close() { if (s != null) { s.Close(); s = null; } }
        public void Dispose() { Close(); }
        public virtual bool ReadBoolean() { Fill(1); return buf[0] != 0; }
        public virtual byte ReadByte() { Fill(1); return buf[0]; }
        public virtual sbyte ReadSByte() { Fill(1); return (sbyte)buf[0]; }
        public virtual char ReadChar() { int c = ReadByte(); return (char)c; }
        public virtual short ReadInt16() { Fill(2); return (short)(buf[0] | (buf[1] << 8)); }
        public virtual ushort ReadUInt16() { Fill(2); return (ushort)(buf[0] | (buf[1] << 8)); }
        public virtual int ReadInt32() { Fill(4); return buf[0] | (buf[1] << 8) | (buf[2] << 16) | (buf[3] << 24); }
        public virtual uint ReadUInt32() { return (uint)ReadInt32(); }
        public virtual long ReadInt64() { uint lo = (uint)ReadInt32(); uint hi = (uint)ReadInt32(); return (long)(((ulong)hi << 32) | lo); }
        public virtual ulong ReadUInt64() { return (ulong)ReadInt64(); }
        public virtual float ReadSingle() { return IORT.BitsToSingle(ReadInt32()); }
        public virtual double ReadDouble() { return IORT.BitsToDouble(ReadInt64()); }
        public virtual byte[] ReadBytes(int count)
        {
            // at most what is there: a damaged file may ask for 2 GB
            if (s.CanSeek && count > 0) count = (int)Math.Min(count, Math.Max(0, s.Length - s.Position));
            byte[] r = new byte[count];
            int got = 0;
            while (got < count) { int n = s.Read(r, got, count - got); if (n <= 0) break; got += n; }
            if (got < count) { byte[] t = new byte[got]; Array.Copy(r, 0, t, 0, got); r = t; }
            return r;
        }
        protected internal int Read7BitEncodedInt()
        {
            int result = 0, shift = 0;
            while (true)
            {
                byte b = ReadByte();
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
                if (shift >= 35) throw new FormatException("Too many bytes in what should have been a 7-bit encoded integer.");
            }
        }
        public virtual string ReadString()
        {
            int n = Read7BitEncodedInt();
            if (n == 0) return "";
            byte[] b = ReadBytes(n);
            if (b.Length < n) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(b, 0, n);
        }
    }

    public class BinaryWriter : IDisposable
    {
        private Stream s; private byte[] buf = new byte[16];
        public BinaryWriter(Stream output) { if (output == null) throw new ArgumentNullException("output"); s = output; }
        public virtual Stream BaseStream { get { return s; } }
        public virtual void Close() { if (s != null) { s.Close(); s = null; } }
        public void Dispose() { Close(); }
        public virtual void Flush() { s.Flush(); }
        public virtual void Write(bool value) { buf[0] = (byte)(value ? 1 : 0); s.Write(buf, 0, 1); }
        public virtual void Write(byte value) { buf[0] = value; s.Write(buf, 0, 1); }
        public virtual void Write(sbyte value) { buf[0] = (byte)value; s.Write(buf, 0, 1); }
        public virtual void Write(short value) { buf[0] = (byte)value; buf[1] = (byte)(value >> 8); s.Write(buf, 0, 2); }
        public virtual void Write(ushort value) { Write((short)value); }
        public virtual void Write(int value) { buf[0] = (byte)value; buf[1] = (byte)(value >> 8); buf[2] = (byte)(value >> 16); buf[3] = (byte)(value >> 24); s.Write(buf, 0, 4); }
        public virtual void Write(uint value) { Write((int)value); }
        public virtual void Write(long value) { Write((int)value); Write((int)(value >> 32)); }
        public virtual void Write(ulong value) { Write((long)value); }
        public virtual void Write(float value) { Write(IORT.SingleToBits(value)); }
        public virtual void Write(double value) { Write(IORT.DoubleToBits(value)); }
        public virtual void Write(byte[] buffer) { s.Write(buffer, 0, buffer.Length); }
        public virtual void Write(byte[] buffer, int index, int count) { s.Write(buffer, index, count); }
        public virtual void Write(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            byte[] b = Encoding.UTF8.GetBytes(value);
            uint n = (uint)b.Length;
            while (n >= 0x80) { Write((byte)(n | 0x80)); n >>= 7; }
            Write((byte)n);
            s.Write(b, 0, b.Length);
        }
    }
}

namespace System.Text
{
    public abstract class Encoding
    {
        private static readonly Encoding utf8 = new UTF8Encoding();
        public static Encoding UTF8 { get { return utf8; } }
        public abstract byte[] GetBytes(string s);
        public abstract string GetString(byte[] bytes, int index, int count);
        public string GetString(byte[] bytes) { return GetString(bytes, 0, bytes.Length); }
    }

    public class UTF8Encoding : Encoding
    {
        public override byte[] GetBytes(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int c = s[i];
                if (c < 0x80) n += 1; else if (c < 0x800) n += 2;
                else if (c >= 0xD800 && c <= 0xDBFF && i + 1 < s.Length && s[i + 1] >= 0xDC00 && s[i + 1] <= 0xDFFF) { n += 4; i++; }
                else n += 3;
            }
            byte[] r = new byte[n];
            int k = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int c = s[i];
                if (c >= 0xD800 && c <= 0xDBFF && i + 1 < s.Length && s[i + 1] >= 0xDC00 && s[i + 1] <= 0xDFFF)
                {
                    c = 0x10000 + ((c - 0xD800) << 10) + (s[i + 1] - 0xDC00); i++;
                    r[k++] = (byte)(0xF0 | (c >> 18)); r[k++] = (byte)(0x80 | ((c >> 12) & 0x3F)); r[k++] = (byte)(0x80 | ((c >> 6) & 0x3F)); r[k++] = (byte)(0x80 | (c & 0x3F));
                }
                else if (c < 0x80) r[k++] = (byte)c;
                else if (c < 0x800) { r[k++] = (byte)(0xC0 | (c >> 6)); r[k++] = (byte)(0x80 | (c & 0x3F)); }
                else { r[k++] = (byte)(0xE0 | (c >> 12)); r[k++] = (byte)(0x80 | ((c >> 6) & 0x3F)); r[k++] = (byte)(0x80 | (c & 0x3F)); }
            }
            return r;
        }
        public override string GetString(byte[] b, int index, int count)
        {
            var sb = new StringBuilder(count);
            int i = index, end = index + count;
            while (i < end)
            {
                int c = b[i];
                if (c < 0x80) { sb.Append((char)c); i++; }
                else if ((c & 0xE0) == 0xC0 && i + 1 < end) { sb.Append((char)(((c & 0x1F) << 6) | (b[i + 1] & 0x3F))); i += 2; }
                else if ((c & 0xF0) == 0xE0 && i + 2 < end) { sb.Append((char)(((c & 0x0F) << 12) | ((b[i + 1] & 0x3F) << 6) | (b[i + 2] & 0x3F))); i += 3; }
                else if ((c & 0xF8) == 0xF0 && i + 3 < end)
                {
                    int u = (((c & 0x07) << 18) | ((b[i + 1] & 0x3F) << 12) | ((b[i + 2] & 0x3F) << 6) | (b[i + 3] & 0x3F)) - 0x10000;
                    sb.Append((char)(0xD800 + (u >> 10))); sb.Append((char)(0xDC00 + (u & 0x3FF))); i += 4;
                }
                else { sb.Append((char)0xFFFD); i++; }
            }
            return sb.ToString();
        }
    }
}
