// Minimal ReadOnlySpan<T>/Span<T>: just enough for the code Roslyn emits when it targets
// .NET 8+ (string.Concat over spans for `string + char`). Layout { pointer, length } is
// relied on by runtime/cil_runtime.c (cil_span_init). A span only lives on the stack, where
// the conservative stack scan keeps the memory it points into alive.
using Cil2C.Runtime;

namespace System
{
    public unsafe struct ReadOnlySpan<T>
    {
        internal void* _pointer;
        internal int _length;

        [RuntimeImport("cil_span_init")] public extern ReadOnlySpan(ref T reference);

        public int Length { get { return _length; } }
        public bool IsEmpty { get { return _length == 0; } }

        public static implicit operator ReadOnlySpan<T>(T[] array)
        {
            ReadOnlySpan<T> s = default(ReadOnlySpan<T>);
            if (array != null && array.Length > 0) { s._pointer = RT.ArrayData(array); s._length = array.Length; }
            return s;
        }
    }

    public unsafe struct Span<T>
    {
        internal void* _pointer;
        internal int _length;

        [RuntimeImport("cil_span_init")] public extern Span(ref T reference);

        public int Length { get { return _length; } }
        public static implicit operator ReadOnlySpan<T>(Span<T> span)
        {
            ReadOnlySpan<T> s = default(ReadOnlySpan<T>);
            s._pointer = span._pointer;
            s._length = span._length;
            return s;
        }
    }
}
