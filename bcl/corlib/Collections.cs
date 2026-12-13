// Collections: the interfaces, List<T>, Dictionary<TKey,TValue>, Queue<T>, Stack<T>,
// HashSet<T>, comparers. Behaviour (enumeration order, exceptions and their messages,
// version checks) follows .NET so that test output can be compared directly.
using Cil2C.Runtime;

namespace System.Collections
{
    public interface IEnumerable { IEnumerator GetEnumerator(); }
    public interface IEnumerator { bool MoveNext(); object Current { get; } void Reset(); }
    public interface ICollection : IEnumerable { int Count { get; } }
    public interface IComparer { int Compare(object x, object y); }
    public interface IEqualityComparer { bool Equals(object x, object y); int GetHashCode(object obj); }
}

namespace System.Collections.Generic
{
    public interface IEnumerable<out T> : IEnumerable { new IEnumerator<T> GetEnumerator(); }
    public interface IEnumerator<out T> : IDisposable, IEnumerator { new T Current { get; } }
    public interface ICollection<T> : IEnumerable<T>
    {
        int Count { get; }
        bool IsReadOnly { get; }
        void Add(T item);
        void Clear();
        bool Contains(T item);
        void CopyTo(T[] array, int arrayIndex);
        bool Remove(T item);
    }
    public interface IList<T> : ICollection<T>
    {
        T this[int index] { get; set; }
        int IndexOf(T item);
        void Insert(int index, T item);
        void RemoveAt(int index);
    }
    public interface IReadOnlyCollection<out T> : IEnumerable<T> { int Count { get; } }
    public interface IReadOnlyList<out T> : IReadOnlyCollection<T> { T this[int index] { get; } }
    public interface IDictionary<TKey, TValue> : ICollection<KeyValuePair<TKey, TValue>>
    {
        TValue this[TKey key] { get; set; }
        void Add(TKey key, TValue value);
        bool ContainsKey(TKey key);
        bool Remove(TKey key);
        bool TryGetValue(TKey key, out TValue value);
    }
    public interface IEqualityComparer<in T> { bool Equals(T x, T y); int GetHashCode(T obj); }
    public interface IComparer<in T> { int Compare(T x, T y); }

    public class KeyNotFoundException : SystemException
    {
        public KeyNotFoundException() : base("The given key was not present in the dictionary.") { }
        public KeyNotFoundException(string message) : base(message) { }
    }

    internal static class ThrowHelper
    {
        internal static void Modified() { throw new InvalidOperationException("Collection was modified; enumeration operation may not execute."); }
        internal static void IndexRange() { throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection."); }
        internal static void Empty(string what) { throw new InvalidOperationException(what); }
    }

    // ---------------------------------------------------------------- comparers

    public abstract class EqualityComparer<T> : IEqualityComparer<T>
    {
        private static EqualityComparer<T> defaultComparer;
        public static EqualityComparer<T> Default
        {
            get
            {
                if (defaultComparer == null) defaultComparer = Create();
                return defaultComparer;
            }
        }
        // cil2c replaces this body: T implementing IEquatable<T> gets GenericEqualityComparer<T>
        // (no boxing); everything else gets ObjectEqualityComparer<T>.
        private static EqualityComparer<T> Create() { return new ObjectEqualityComparer<T>(); }
        public abstract bool Equals(T x, T y);
        public abstract int GetHashCode(T obj);
    }

    internal sealed class ObjectEqualityComparer<T> : EqualityComparer<T>
    {
        public override bool Equals(T x, T y)
        {
            if (x != null) return y != null && x.Equals(y);
            return y == null;
        }
        public override int GetHashCode(T obj) { return obj == null ? 0 : obj.GetHashCode(); }
    }

    internal sealed class GenericEqualityComparer<T> : EqualityComparer<T> where T : IEquatable<T>
    {
        public override bool Equals(T x, T y)
        {
            if (x != null) return y != null && x.Equals(y);
            return y == null;
        }
        public override int GetHashCode(T obj) { return obj == null ? 0 : obj.GetHashCode(); }
    }

    public abstract class Comparer<T> : IComparer<T>
    {
        private static Comparer<T> defaultComparer;
        public static Comparer<T> Default
        {
            get
            {
                if (defaultComparer == null) defaultComparer = new ObjectComparer<T>();
                return defaultComparer;
            }
        }
        public abstract int Compare(T x, T y);
        public static Comparer<T> Create(Comparison<T> comparison) { return new ComparisonComparer<T>(comparison); }
    }

    internal sealed class ObjectComparer<T> : Comparer<T>
    {
        public override int Compare(T x, T y)
        {
            if (x == null) return y == null ? 0 : -1;
            if (y == null) return 1;
            object ox = x;
            IComparable<T> g = ox as IComparable<T>;
            if (g != null) return g.CompareTo(y);
            IComparable c = ox as IComparable;
            if (c != null) return c.CompareTo(y);
            throw new InvalidOperationException("Failed to compare two elements in the array.");
        }
    }

    internal sealed class ComparisonComparer<T> : Comparer<T>
    {
        private readonly Comparison<T> comparison;
        public ComparisonComparer(Comparison<T> comparison) { this.comparison = comparison; }
        public override int Compare(T x, T y) { return comparison(x, y); }
    }

    internal static class ArraySortHelper<T>
    {
        // Introsort-like: quicksort with median-of-three, insertion sort for small ranges,
        // heapsort fallback on deep recursion. Not stable (neither is .NET's).
        internal static void Sort(T[] a, int index, int length, IComparer<T> c)
        {
            if (index < 0 || length < 0 || index > a.Length - length) throw new ArgumentOutOfRangeException("index");
            if (length > 1) Intro(a, index, index + length - 1, 2 * Log2(length), c);
        }
        static int Log2(int n) { int r = 0; while (n > 1) { n >>= 1; r++; } return r + 1; }
        static void Swap(T[] a, int i, int j) { T t = a[i]; a[i] = a[j]; a[j] = t; }
        static void Intro(T[] a, int lo, int hi, int depth, IComparer<T> c)
        {
            while (hi > lo)
            {
                int n = hi - lo + 1;
                if (n <= 16) { Insertion(a, lo, hi, c); return; }
                if (depth-- == 0) { Heap(a, lo, hi, c); return; }
                int mid = lo + (hi - lo) / 2;
                if (c.Compare(a[lo], a[mid]) > 0) Swap(a, lo, mid);
                if (c.Compare(a[lo], a[hi]) > 0) Swap(a, lo, hi);
                if (c.Compare(a[mid], a[hi]) > 0) Swap(a, mid, hi);
                T pivot = a[mid];
                Swap(a, mid, hi - 1);
                int l = lo, r = hi - 1;
                while (l < r)
                {
                    while (c.Compare(a[++l], pivot) < 0) { }
                    while (c.Compare(pivot, a[--r]) < 0) { }
                    if (l >= r) break;
                    Swap(a, l, r);
                }
                if (l != hi - 1) Swap(a, l, hi - 1);
                Intro(a, l + 1, hi, depth, c);
                hi = l - 1;
            }
        }
        static void Insertion(T[] a, int lo, int hi, IComparer<T> c)
        {
            for (int i = lo; i < hi; i++)
            {
                int j = i;
                T t = a[i + 1];
                while (j >= lo && c.Compare(t, a[j]) < 0) { a[j + 1] = a[j]; j--; }
                a[j + 1] = t;
            }
        }
        static void Heap(T[] a, int lo, int hi, IComparer<T> c)
        {
            int n = hi - lo + 1;
            for (int i = n / 2; i >= 1; i--) Down(a, i, n, lo, c);
            for (int i = n; i > 1; i--) { Swap(a, lo, lo + i - 1); Down(a, 1, i - 1, lo, c); }
        }
        static void Down(T[] a, int i, int n, int lo, IComparer<T> c)
        {
            T d = a[lo + i - 1];
            while (i <= n / 2)
            {
                int child = 2 * i;
                if (child < n && c.Compare(a[lo + child - 1], a[lo + child]) < 0) child++;
                if (!(c.Compare(d, a[lo + child - 1]) < 0)) break;
                a[lo + i - 1] = a[lo + child - 1];
                i = child;
            }
            a[lo + i - 1] = d;
        }
    }

    // ---------------------------------------------------------------- List<T>

    public class List<T> : IList<T>, IReadOnlyList<T>
    {
        private T[] _items;
        private int _size;
        private int _version;

        public List() { _items = EmptyArray<T>.Value; }
        public List(int capacity)
        {
            if (capacity < 0) throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
            _items = capacity == 0 ? EmptyArray<T>.Value : new T[capacity];
        }
        public List(IEnumerable<T> collection)
        {
            if (collection == null) throw new ArgumentNullException("collection");
            _items = EmptyArray<T>.Value;
            foreach (T item in collection) Add(item);
        }

        public int Count { get { return _size; } }
        public bool IsReadOnly { get { return false; } }
        public int Capacity
        {
            get { return _items.Length; }
            set
            {
                if (value < _size) throw new ArgumentOutOfRangeException("value");
                if (value != _items.Length)
                {
                    T[] n = new T[value];
                    Array.Copy(_items, 0, n, 0, _size);
                    _items = n;
                }
            }
        }

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_size) ThrowHelper.IndexRange();
                return _items[index];
            }
            set
            {
                if ((uint)index >= (uint)_size) ThrowHelper.IndexRange();
                _items[index] = value;
                _version++;
            }
        }

        private void Grow(int min)
        {
            int n = _items.Length == 0 ? 4 : _items.Length * 2;
            if (n < min) n = min;
            Capacity = n;
        }

        public void Add(T item)
        {
            _version++;
            if (_size == _items.Length) Grow(_size + 1);
            _items[_size++] = item;
        }
        public void AddRange(IEnumerable<T> collection)
        {
            if (collection == null) throw new ArgumentNullException("collection");
            foreach (T item in collection) Add(item);
        }
        public void Insert(int index, T item)
        {
            if ((uint)index > (uint)_size) throw new ArgumentOutOfRangeException("index", "Index must be within the bounds of the List.");
            if (_size == _items.Length) Grow(_size + 1);
            if (index < _size) Array.Copy(_items, index, _items, index + 1, _size - index);
            _items[index] = item;
            _size++;
            _version++;
        }
        public void RemoveAt(int index)
        {
            if ((uint)index >= (uint)_size) ThrowHelper.IndexRange();
            _size--;
            if (index < _size) Array.Copy(_items, index + 1, _items, index, _size - index);
            _items[_size] = default(T);
            _version++;
        }
        public void RemoveRange(int index, int count)
        {
            if (index < 0 || count < 0 || _size - index < count) throw new ArgumentOutOfRangeException("index");
            if (count == 0) return;
            _size -= count;
            if (index < _size) Array.Copy(_items, index + count, _items, index, _size - index);
            Array.Clear(_items, _size, count);
            _version++;
        }
        public bool Remove(T item)
        {
            int i = IndexOf(item);
            if (i < 0) return false;
            RemoveAt(i);
            return true;
        }
        public int RemoveAll(Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException("match");
            int free = 0;
            while (free < _size && !match(_items[free])) free++;
            if (free >= _size) return 0;
            int cur = free + 1;
            while (cur < _size)
            {
                while (cur < _size && match(_items[cur])) cur++;
                if (cur < _size) _items[free++] = _items[cur++];
            }
            Array.Clear(_items, free, _size - free);
            int removed = _size - free;
            _size = free;
            _version++;
            return removed;
        }
        public void Clear()
        {
            _version++;
            if (_size > 0) Array.Clear(_items, 0, _size);
            _size = 0;
        }
        public int IndexOf(T item)
        {
            var c = EqualityComparer<T>.Default;
            for (int i = 0; i < _size; i++) if (c.Equals(_items[i], item)) return i;
            return -1;
        }
        public int LastIndexOf(T item)
        {
            var c = EqualityComparer<T>.Default;
            for (int i = _size - 1; i >= 0; i--) if (c.Equals(_items[i], item)) return i;
            return -1;
        }
        public bool Contains(T item) { return IndexOf(item) >= 0; }
        public bool Exists(Predicate<T> match) { return FindIndex(match) >= 0; }
        public T Find(Predicate<T> match)
        {
            int i = FindIndex(match);
            return i < 0 ? default(T) : _items[i];
        }
        public int FindIndex(Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException("match");
            for (int i = 0; i < _size; i++) if (match(_items[i])) return i;
            return -1;
        }
        public List<T> FindAll(Predicate<T> match)
        {
            var r = new List<T>();
            for (int i = 0; i < _size; i++) if (match(_items[i])) r.Add(_items[i]);
            return r;
        }
        public bool TrueForAll(Predicate<T> match)
        {
            for (int i = 0; i < _size; i++) if (!match(_items[i])) return false;
            return true;
        }
        public void ForEach(Action<T> action)
        {
            if (action == null) throw new ArgumentNullException("action");
            int v = _version;
            for (int i = 0; i < _size; i++)
            {
                if (v != _version) break;
                action(_items[i]);
            }
            if (v != _version) ThrowHelper.Modified();
        }
        public List<TOutput> ConvertAll<TOutput>(Converter<T, TOutput> converter)
        {
            var r = new List<TOutput>(_size);
            for (int i = 0; i < _size; i++) r.Add(converter(_items[i]));
            return r;
        }
        public List<T> GetRange(int index, int count)
        {
            if (index < 0 || count < 0 || _size - index < count) throw new ArgumentOutOfRangeException("index");
            var r = new List<T>(count);
            Array.Copy(_items, index, r._items, 0, count);
            r._size = count;
            return r;
        }
        public T[] ToArray()
        {
            T[] a = new T[_size];
            Array.Copy(_items, 0, a, 0, _size);
            return a;
        }
        public void CopyTo(T[] array) { CopyTo(array, 0); }
        public void CopyTo(T[] array, int arrayIndex) { Array.Copy(_items, 0, array, arrayIndex, _size); }
        public void Reverse()
        {
            int i = 0, j = _size - 1;
            while (i < j) { T t = _items[i]; _items[i] = _items[j]; _items[j] = t; i++; j--; }
            _version++;
        }
        public void Sort() { Sort(0, _size, null); }
        public void Sort(IComparer<T> comparer) { Sort(0, _size, comparer); }
        public void Sort(int index, int count, IComparer<T> comparer)
        {
            Array.Sort(_items, index, count, comparer);
            _version++;
        }
        public void Sort(Comparison<T> comparison)
        {
            if (comparison == null) throw new ArgumentNullException("comparison");
            if (_size > 1) ArraySortHelper<T>.Sort(_items, 0, _size, new ComparisonComparer<T>(comparison));
            _version++;
        }

        public Enumerator GetEnumerator() { return new Enumerator(this); }
        IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this); }
        IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

        public struct Enumerator : IEnumerator<T>
        {
            private List<T> list;
            private int index;
            private int version;
            private T current;

            internal Enumerator(List<T> list) { this.list = list; index = 0; version = list._version; current = default(T); }
            public void Dispose() { }
            public bool MoveNext()
            {
                List<T> l = list;
                if (version == l._version && ((uint)index < (uint)l._size))
                {
                    current = l._items[index];
                    index++;
                    return true;
                }
                if (version != list._version) ThrowHelper.Modified();
                index = list._size + 1;
                current = default(T);
                return false;
            }
            public T Current { get { return current; } }
            object IEnumerator.Current { get { return current; } }
            void IEnumerator.Reset() { if (version != list._version) ThrowHelper.Modified(); index = 0; current = default(T); }
        }
    }

    // ---------------------------------------------------------------- Dictionary<TKey,TValue>

    public struct KeyValuePair<TKey, TValue>
    {
        private TKey key;
        private TValue value;
        public KeyValuePair(TKey key, TValue value) { this.key = key; this.value = value; }
        public TKey Key { get { return key; } }
        public TValue Value { get { return value; } }
        public override string ToString()
        {
            return "[" + (key != null ? key.ToString() : "") + ", " + (value != null ? value.ToString() : "") + "]";
        }
    }

    public class Dictionary<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyCollection<KeyValuePair<TKey, TValue>>
    {
        private struct Entry
        {
            public int hashCode;   // lower 31 bits of the hash, -1 if the entry is free
            public int next;       // index of the next entry in the bucket chain / free list, -1 = end
            public TKey key;
            public TValue value;
        }

        private int[] buckets;     // 1-based entry index, 0 = empty
        private Entry[] entries;
        private int count;
        private int version;
        private int freeList;
        private int freeCount;
        private IEqualityComparer<TKey> comparer;
        private KeyCollection keys;
        private ValueCollection values;

        public Dictionary() : this(0, null) { }
        public Dictionary(int capacity) : this(capacity, null) { }
        public Dictionary(IEqualityComparer<TKey> comparer) : this(0, comparer) { }
        public Dictionary(int capacity, IEqualityComparer<TKey> comparer)
        {
            if (capacity < 0) throw new ArgumentOutOfRangeException("capacity");
            if (capacity > 0) Initialize(capacity);
            this.comparer = comparer != null ? comparer : EqualityComparer<TKey>.Default;
        }

        private static int NextSize(int min)
        {
            int[] primes = { 3, 7, 11, 17, 23, 29, 37, 47, 59, 71, 89, 107, 131, 163, 197, 239, 293, 353, 431, 521, 631, 761, 919, 1103, 1327, 1597, 1931, 2333, 2801, 3371, 4049, 4861, 5839, 7013, 8419, 10103, 12143, 14591, 17519, 21023, 25229, 30293, 36353, 43627, 52361, 62851, 75431, 90523, 108631, 130363, 156437, 187751, 225307, 270371, 324449, 389357, 467237, 560689, 672827, 807403, 968897, 1162687, 1395263, 1674319, 2009191, 2411033, 2893249, 3471899, 4166287, 4999559, 5999471, 7199369 };
            for (int i = 0; i < primes.Length; i++) if (primes[i] >= min) return primes[i];
            for (int i = min | 1; i < int.MaxValue; i += 2)
            {
                bool prime = true;
                for (int d = 3; d * d <= i; d += 2) if (i % d == 0) { prime = false; break; }
                if (prime) return i;
            }
            return min;
        }

        private void Initialize(int capacity)
        {
            int size = NextSize(capacity);
            buckets = new int[size];
            entries = new Entry[size];
            freeList = -1;
        }

        public int Count { get { return count - freeCount; } }
        public bool IsReadOnly { get { return false; } }
        public IEqualityComparer<TKey> Comparer { get { return comparer; } }

        private int FindEntry(TKey key)
        {
            if (key == null) throw new ArgumentNullException("key");
            if (buckets == null) return -1;
            int hash = comparer.GetHashCode(key) & 0x7FFFFFFF;
            for (int i = buckets[hash % buckets.Length] - 1; i >= 0; i = entries[i].next)
                if (entries[i].hashCode == hash && comparer.Equals(entries[i].key, key)) return i;
            return -1;
        }

        public TValue this[TKey key]
        {
            get
            {
                int i = FindEntry(key);
                if (i >= 0) return entries[i].value;
                throw new KeyNotFoundException("The given key '" + key.ToString() + "' was not present in the dictionary.");
            }
            set { Insert(key, value, false); }
        }

        public void Add(TKey key, TValue value) { Insert(key, value, true); }

        private void Insert(TKey key, TValue value, bool add)
        {
            if (key == null) throw new ArgumentNullException("key");
            if (buckets == null) Initialize(0);
            int hash = comparer.GetHashCode(key) & 0x7FFFFFFF;
            int b = hash % buckets.Length;
            for (int i = buckets[b] - 1; i >= 0; i = entries[i].next)
            {
                if (entries[i].hashCode == hash && comparer.Equals(entries[i].key, key))
                {
                    if (add) throw new ArgumentException("An item with the same key has already been added. Key: " + key.ToString());
                    entries[i].value = value;
                    version++;
                    return;
                }
            }
            int index;
            if (freeCount > 0)
            {
                index = freeList;
                freeList = entries[index].next;
                freeCount--;
            }
            else
            {
                if (count == entries.Length)
                {
                    Resize();
                    b = hash % buckets.Length;
                }
                index = count;
                count++;
            }
            entries[index].hashCode = hash;
            entries[index].next = buckets[b] - 1;
            entries[index].key = key;
            entries[index].value = value;
            buckets[b] = index + 1;
            version++;
        }

        private void Resize()
        {
            int newSize = NextSize(count * 2);
            int[] nb = new int[newSize];
            Entry[] ne = new Entry[newSize];
            Array.Copy(entries, 0, ne, 0, count);
            for (int i = 0; i < count; i++)
            {
                if (ne[i].hashCode >= 0)
                {
                    int b = ne[i].hashCode % newSize;
                    ne[i].next = nb[b] - 1;
                    nb[b] = i + 1;
                }
            }
            buckets = nb;
            entries = ne;
        }

        public bool Remove(TKey key)
        {
            if (key == null) throw new ArgumentNullException("key");
            if (buckets == null) return false;
            int hash = comparer.GetHashCode(key) & 0x7FFFFFFF;
            int b = hash % buckets.Length;
            int last = -1;
            for (int i = buckets[b] - 1; i >= 0; last = i, i = entries[i].next)
            {
                if (entries[i].hashCode == hash && comparer.Equals(entries[i].key, key))
                {
                    if (last < 0) buckets[b] = entries[i].next + 1;
                    else entries[last].next = entries[i].next;
                    entries[i].hashCode = -1;
                    entries[i].next = freeList;
                    entries[i].key = default(TKey);
                    entries[i].value = default(TValue);
                    freeList = i;
                    freeCount++;
                    version++;
                    return true;
                }
            }
            return false;
        }

        public bool TryGetValue(TKey key, out TValue value)
        {
            int i = FindEntry(key);
            if (i >= 0) { value = entries[i].value; return true; }
            value = default(TValue);
            return false;
        }
        public bool ContainsKey(TKey key) { return FindEntry(key) >= 0; }
        public bool ContainsValue(TValue value)
        {
            var c = EqualityComparer<TValue>.Default;
            for (int i = 0; i < count; i++) if (entries[i].hashCode >= 0 && c.Equals(entries[i].value, value)) return true;
            return false;
        }
        public void Clear()
        {
            if (count > 0)
            {
                for (int i = 0; i < buckets.Length; i++) buckets[i] = 0;
                Array.Clear(entries, 0, count);
                freeList = -1;
                count = 0;
                freeCount = 0;
                version++;
            }
        }

        void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> item) { Add(item.Key, item.Value); }
        bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> item)
        {
            int i = FindEntry(item.Key);
            return i >= 0 && EqualityComparer<TValue>.Default.Equals(entries[i].value, item.Value);
        }
        bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> item)
        {
            int i = FindEntry(item.Key);
            if (i >= 0 && EqualityComparer<TValue>.Default.Equals(entries[i].value, item.Value)) { Remove(item.Key); return true; }
            return false;
        }
        public void CopyTo(KeyValuePair<TKey, TValue>[] array, int index)
        {
            for (int i = 0; i < count; i++)
                if (entries[i].hashCode >= 0) array[index++] = new KeyValuePair<TKey, TValue>(entries[i].key, entries[i].value);
        }

        public KeyCollection Keys { get { if (keys == null) keys = new KeyCollection(this); return keys; } }
        public ValueCollection Values { get { if (values == null) values = new ValueCollection(this); return values; } }

        public Enumerator GetEnumerator() { return new Enumerator(this); }
        IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() { return new Enumerator(this); }
        IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

        public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>
        {
            private Dictionary<TKey, TValue> d;
            private int version;
            private int index;
            private KeyValuePair<TKey, TValue> current;

            internal Enumerator(Dictionary<TKey, TValue> d) { this.d = d; version = d.version; index = 0; current = default(KeyValuePair<TKey, TValue>); }
            public bool MoveNext()
            {
                if (version != d.version) ThrowHelper.Modified();
                while ((uint)index < (uint)d.count)
                {
                    int i = index++;
                    if (d.entries[i].hashCode >= 0)
                    {
                        current = new KeyValuePair<TKey, TValue>(d.entries[i].key, d.entries[i].value);
                        return true;
                    }
                }
                index = d.count + 1;
                current = default(KeyValuePair<TKey, TValue>);
                return false;
            }
            public KeyValuePair<TKey, TValue> Current { get { return current; } }
            object IEnumerator.Current { get { return current; } }
            void IEnumerator.Reset() { if (version != d.version) ThrowHelper.Modified(); index = 0; current = default(KeyValuePair<TKey, TValue>); }
            public void Dispose() { }
        }

        public sealed class KeyCollection : ICollection<TKey>, IReadOnlyCollection<TKey>
        {
            private Dictionary<TKey, TValue> d;
            public KeyCollection(Dictionary<TKey, TValue> dictionary) { d = dictionary; }
            public int Count { get { return d.Count; } }
            public bool IsReadOnly { get { return true; } }
            public void Add(TKey item) { throw new NotSupportedException("Mutating a key collection derived from a dictionary is not allowed."); }
            public void Clear() { throw new NotSupportedException("Mutating a key collection derived from a dictionary is not allowed."); }
            public bool Remove(TKey item) { throw new NotSupportedException("Mutating a key collection derived from a dictionary is not allowed."); }
            public bool Contains(TKey item) { return d.ContainsKey(item); }
            public void CopyTo(TKey[] array, int index)
            {
                for (int i = 0; i < d.count; i++) if (d.entries[i].hashCode >= 0) array[index++] = d.entries[i].key;
            }
            public Enumerator GetEnumerator() { return new Enumerator(d); }
            IEnumerator<TKey> IEnumerable<TKey>.GetEnumerator() { return new Enumerator(d); }
            IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(d); }

            public struct Enumerator : IEnumerator<TKey>
            {
                private Dictionary<TKey, TValue> d;
                private int index, version;
                private TKey current;
                internal Enumerator(Dictionary<TKey, TValue> d) { this.d = d; version = d.version; index = 0; current = default(TKey); }
                public bool MoveNext()
                {
                    if (version != d.version) ThrowHelper.Modified();
                    while ((uint)index < (uint)d.count)
                    {
                        int i = index++;
                        if (d.entries[i].hashCode >= 0) { current = d.entries[i].key; return true; }
                    }
                    index = d.count + 1;
                    current = default(TKey);
                    return false;
                }
                public TKey Current { get { return current; } }
                object IEnumerator.Current { get { return current; } }
                void IEnumerator.Reset() { index = 0; current = default(TKey); }
                public void Dispose() { }
            }
        }

        public sealed class ValueCollection : ICollection<TValue>, IReadOnlyCollection<TValue>
        {
            private Dictionary<TKey, TValue> d;
            public ValueCollection(Dictionary<TKey, TValue> dictionary) { d = dictionary; }
            public int Count { get { return d.Count; } }
            public bool IsReadOnly { get { return true; } }
            public void Add(TValue item) { throw new NotSupportedException("Mutating a value collection derived from a dictionary is not allowed."); }
            public void Clear() { throw new NotSupportedException("Mutating a value collection derived from a dictionary is not allowed."); }
            public bool Remove(TValue item) { throw new NotSupportedException("Mutating a value collection derived from a dictionary is not allowed."); }
            public bool Contains(TValue item) { return d.ContainsValue(item); }
            public void CopyTo(TValue[] array, int index)
            {
                for (int i = 0; i < d.count; i++) if (d.entries[i].hashCode >= 0) array[index++] = d.entries[i].value;
            }
            public Enumerator GetEnumerator() { return new Enumerator(d); }
            IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() { return new Enumerator(d); }
            IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(d); }

            public struct Enumerator : IEnumerator<TValue>
            {
                private Dictionary<TKey, TValue> d;
                private int index, version;
                private TValue current;
                internal Enumerator(Dictionary<TKey, TValue> d) { this.d = d; version = d.version; index = 0; current = default(TValue); }
                public bool MoveNext()
                {
                    if (version != d.version) ThrowHelper.Modified();
                    while ((uint)index < (uint)d.count)
                    {
                        int i = index++;
                        if (d.entries[i].hashCode >= 0) { current = d.entries[i].value; return true; }
                    }
                    index = d.count + 1;
                    current = default(TValue);
                    return false;
                }
                public TValue Current { get { return current; } }
                object IEnumerator.Current { get { return current; } }
                void IEnumerator.Reset() { index = 0; current = default(TValue); }
                public void Dispose() { }
            }
        }
    }

    // ---------------------------------------------------------------- Queue<T>, Stack<T>, HashSet<T>

    public class Queue<T> : IEnumerable<T>, IReadOnlyCollection<T>
    {
        private T[] _array = new T[4];
        private int _head, _tail, _size, _version;

        public Queue() { }
        public Queue(int capacity) { _array = new T[capacity < 1 ? 1 : capacity]; }
        public int Count { get { return _size; } }
        public void Enqueue(T item)
        {
            if (_size == _array.Length)
            {
                T[] n = new T[_array.Length * 2];
                for (int i = 0; i < _size; i++) n[i] = _array[(_head + i) % _array.Length];
                _array = n; _head = 0; _tail = _size;
            }
            _array[_tail] = item;
            _tail = (_tail + 1) % _array.Length;
            _size++;
            _version++;
        }
        public T Dequeue()
        {
            if (_size == 0) ThrowHelper.Empty("Queue empty.");
            T r = _array[_head];
            _array[_head] = default(T);
            _head = (_head + 1) % _array.Length;
            _size--;
            _version++;
            return r;
        }
        public T Peek()
        {
            if (_size == 0) ThrowHelper.Empty("Queue empty.");
            return _array[_head];
        }
        public void Clear() { Array.Clear(_array, 0, _array.Length); _head = _tail = _size = 0; _version++; }
        public bool Contains(T item)
        {
            var c = EqualityComparer<T>.Default;
            for (int i = 0; i < _size; i++) if (c.Equals(_array[(_head + i) % _array.Length], item)) return true;
            return false;
        }
        public T[] ToArray()
        {
            T[] r = new T[_size];
            for (int i = 0; i < _size; i++) r[i] = _array[(_head + i) % _array.Length];
            return r;
        }
        public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)new List<T>(ToArray())).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }

    public class Stack<T> : IEnumerable<T>, IReadOnlyCollection<T>
    {
        private T[] _array = new T[4];
        private int _size, _version;

        public int Count { get { return _size; } }
        public void Push(T item)
        {
            if (_size == _array.Length) { T[] n = new T[_array.Length * 2]; Array.Copy(_array, 0, n, 0, _size); _array = n; }
            _array[_size++] = item;
            _version++;
        }
        public T Pop()
        {
            if (_size == 0) ThrowHelper.Empty("Stack empty.");
            T r = _array[--_size];
            _array[_size] = default(T);
            _version++;
            return r;
        }
        public T Peek()
        {
            if (_size == 0) ThrowHelper.Empty("Stack empty.");
            return _array[_size - 1];
        }
        public void Clear() { Array.Clear(_array, 0, _size); _size = 0; _version++; }
        public bool Contains(T item)
        {
            var c = EqualityComparer<T>.Default;
            for (int i = 0; i < _size; i++) if (c.Equals(_array[i], item)) return true;
            return false;
        }
        public T[] ToArray()
        {
            T[] r = new T[_size];
            for (int i = 0; i < _size; i++) r[i] = _array[_size - 1 - i];
            return r;
        }
        public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)new List<T>(ToArray())).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }

    public class HashSet<T> : IEnumerable<T>, IReadOnlyCollection<T>
    {
        private Dictionary<T, bool> d = new Dictionary<T, bool>();
        public HashSet() { }
        public HashSet(IEnumerable<T> collection) { foreach (T x in collection) Add(x); }
        public int Count { get { return d.Count; } }
        public bool Add(T item) { if (d.ContainsKey(item)) return false; d.Add(item, true); return true; }
        public bool Remove(T item) { return d.Remove(item); }
        public bool Contains(T item) { return d.ContainsKey(item); }
        public void Clear() { d.Clear(); }
        public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)d.Keys).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }
}

namespace System.Linq
{
    public static class Enumerable
    {
        public static bool Contains<TSource>(this System.Collections.Generic.IEnumerable<TSource> source, TSource value)
        {
            if (source == null) throw new ArgumentNullException("source");
            var c = System.Collections.Generic.EqualityComparer<TSource>.Default;
            foreach (TSource x in source) if (c.Equals(x, value)) return true;
            return false;
        }
    }
}
