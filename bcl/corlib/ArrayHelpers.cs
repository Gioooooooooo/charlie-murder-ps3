// Generic interfaces of single-dimensional arrays. T[] implements IList<T>, ICollection<T>,
// IEnumerable<T>, IReadOnlyList<T>, IReadOnlyCollection<T> and IEnumerable. cil2c fills the
// interface map of an array type with the static methods below: the method implementing
// interface method `M` of interface `I` (generic arity stripped, "`1" -> "T") is
// `I_M` here, e.g. IListT_get_Item for IList<T>.this[int]. The array is the first parameter,
// which has the same C calling convention as the `this` of an interface call.
using System.Collections;
using System.Collections.Generic;

namespace System
{
    internal static class SZArrayHelper<T>
    {
        static void FixedSize() { throw new NotSupportedException("Collection was of a fixed size."); }

        public static IEnumerator<T> IEnumerableT_GetEnumerator(T[] a) { return new SZArrayEnumerator<T>(a); }
        public static IEnumerator IEnumerable_GetEnumerator(T[] a) { return new SZArrayEnumerator<T>(a); }
        public static int ICollectionT_get_Count(T[] a) { return a.Length; }
        public static bool ICollectionT_get_IsReadOnly(T[] a) { return true; }
        public static void ICollectionT_Add(T[] a, T item) { FixedSize(); }
        public static void ICollectionT_Clear(T[] a) { FixedSize(); }
        public static bool ICollectionT_Contains(T[] a, T item) { return Array.IndexOf(a, item) >= 0; }
        public static void ICollectionT_CopyTo(T[] a, T[] array, int arrayIndex) { Array.Copy(a, 0, array, arrayIndex, a.Length); }
        public static bool ICollectionT_Remove(T[] a, T item) { FixedSize(); return false; }
        public static T IListT_get_Item(T[] a, int index)
        {
            if ((uint)index >= (uint)a.Length) throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
            return a[index];
        }
        public static void IListT_set_Item(T[] a, int index, T value)
        {
            if ((uint)index >= (uint)a.Length) throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
            a[index] = value;
        }
        public static int IListT_IndexOf(T[] a, T item) { return Array.IndexOf(a, item); }
        public static void IListT_Insert(T[] a, int index, T item) { FixedSize(); }
        public static void IListT_RemoveAt(T[] a, int index) { FixedSize(); }
        public static T IReadOnlyListT_get_Item(T[] a, int index) { return IListT_get_Item(a, index); }
        public static int IReadOnlyCollectionT_get_Count(T[] a) { return a.Length; }
    }

    internal sealed class SZArrayEnumerator<T> : IEnumerator<T>
    {
        private T[] array;
        private int index = -1;
        public SZArrayEnumerator(T[] a) { array = a; }
        public bool MoveNext()
        {
            if (index < array.Length - 1) { index++; return true; }
            index = array.Length;
            return false;
        }
        public T Current
        {
            get
            {
                if (index < 0) throw new InvalidOperationException("Enumeration has not started. Call MoveNext.");
                if (index >= array.Length) throw new InvalidOperationException("Enumeration already finished.");
                return array[index];
            }
        }
        object IEnumerator.Current { get { return Current; } }
        public void Reset() { index = -1; }
        public void Dispose() { }
    }
}
