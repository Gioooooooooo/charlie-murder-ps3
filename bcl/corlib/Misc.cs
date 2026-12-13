// Assembly-level attributes the game carries, time, culture, ObjectModel collections.
using System.Collections;
using System.Collections.Generic;
using Cil2C.Runtime;

namespace System
{
    public interface IServiceProvider { object GetService(Type serviceType); }

    public struct TimeSpan : IComparable<TimeSpan>, IEquatable<TimeSpan>
    {
        public const long TicksPerMillisecond = 10000;
        public const long TicksPerSecond = 10000000;
        public const long TicksPerMinute = 600000000;
        public const long TicksPerHour = 36000000000;
        public const long TicksPerDay = 864000000000;
        public static readonly TimeSpan Zero = new TimeSpan(0);
        private long _ticks;
        public TimeSpan(long ticks) { _ticks = ticks; }
        public TimeSpan(int hours, int minutes, int seconds) { _ticks = hours * TicksPerHour + minutes * TicksPerMinute + seconds * TicksPerSecond; }
        public long Ticks { get { return _ticks; } }
        public int Milliseconds { get { return (int)((_ticks / TicksPerMillisecond) % 1000); } }
        public int Seconds { get { return (int)((_ticks / TicksPerSecond) % 60); } }
        public int Minutes { get { return (int)((_ticks / TicksPerMinute) % 60); } }
        public int Hours { get { return (int)((_ticks / TicksPerHour) % 24); } }
        public int Days { get { return (int)(_ticks / TicksPerDay); } }
        public double TotalMilliseconds { get { return (double)_ticks / TicksPerMillisecond; } }
        public double TotalSeconds { get { return (double)_ticks / TicksPerSecond; } }
        public double TotalMinutes { get { return (double)_ticks / TicksPerMinute; } }
        public double TotalHours { get { return (double)_ticks / TicksPerHour; } }
        public static TimeSpan FromMilliseconds(double v) { return new TimeSpan((long)(v * TicksPerMillisecond)); }
        public static TimeSpan FromSeconds(double v) { return new TimeSpan((long)(v * TicksPerSecond)); }
        public static TimeSpan FromTicks(long v) { return new TimeSpan(v); }
        public static TimeSpan operator +(TimeSpan a, TimeSpan b) { return new TimeSpan(a._ticks + b._ticks); }
        public static TimeSpan operator -(TimeSpan a, TimeSpan b) { return new TimeSpan(a._ticks - b._ticks); }
        public static bool operator ==(TimeSpan a, TimeSpan b) { return a._ticks == b._ticks; }
        public static bool operator !=(TimeSpan a, TimeSpan b) { return a._ticks != b._ticks; }
        public static bool operator <(TimeSpan a, TimeSpan b) { return a._ticks < b._ticks; }
        public static bool operator >(TimeSpan a, TimeSpan b) { return a._ticks > b._ticks; }
        public static bool operator <=(TimeSpan a, TimeSpan b) { return a._ticks <= b._ticks; }
        public static bool operator >=(TimeSpan a, TimeSpan b) { return a._ticks >= b._ticks; }
        public int CompareTo(TimeSpan o) { return _ticks < o._ticks ? -1 : (_ticks > o._ticks ? 1 : 0); }
        public bool Equals(TimeSpan o) { return _ticks == o._ticks; }
        public override bool Equals(object o) { return o is TimeSpan && ((TimeSpan)o)._ticks == _ticks; }
        public override int GetHashCode() { return (int)_ticks ^ (int)(_ticks >> 32); }
    }

    public struct DateTime
    {
        private long _ticks;
        public DateTime(long ticks) { _ticks = ticks; }
        public long Ticks { get { return _ticks; } }
        // Monotonic host clock in 100 ns ticks (the game only measures intervals).
        public static DateTime UtcNow { get { return new DateTime(RT.Ticks()); } }
        public static DateTime Now { get { return new DateTime(RT.Ticks()); } }
        public static TimeSpan operator -(DateTime a, DateTime b) { return new TimeSpan(a._ticks - b._ticks); }
        public static bool operator ==(DateTime a, DateTime b) { return a._ticks == b._ticks; }
        public static bool operator !=(DateTime a, DateTime b) { return a._ticks != b._ticks; }
        public override bool Equals(object o) { return o is DateTime && ((DateTime)o)._ticks == _ticks; }
        public override int GetHashCode() { return (int)_ticks ^ (int)(_ticks >> 32); }
    }
}

namespace System.Globalization
{
    public class CultureInfo : IFormatProvider
    {
        private static readonly CultureInfo invariant = new CultureInfo("");
        private string name;
        public CultureInfo(string name) { this.name = name; }
        public static CultureInfo CurrentCulture { get { return invariant; } }
        public static CultureInfo CurrentUICulture { get { return invariant; } }
        public static CultureInfo InvariantCulture { get { return invariant; } }
        public string Name { get { return name; } }
        public string TwoLetterISOLanguageName { get { return name.Length >= 2 ? name.Substring(0, 2) : "iv"; } }
    }
}

namespace System.Collections.ObjectModel
{
    public class Collection<T> : IList<T>, IReadOnlyList<T>
    {
        private readonly List<T> items;
        public Collection() { items = new List<T>(); }
        public Collection(IList<T> list) { items = new List<T>(list); }
        public int Count { get { return items.Count; } }
        public bool IsReadOnly { get { return false; } }
        public T this[int index] { get { return items[index]; } set { SetItem(index, value); } }
        public void Add(T item) { InsertItem(items.Count, item); }
        public void Clear() { ClearItems(); }
        public bool Contains(T item) { return items.Contains(item); }
        public void CopyTo(T[] array, int index) { items.CopyTo(array, index); }
        public int IndexOf(T item) { return items.IndexOf(item); }
        public void Insert(int index, T item) { InsertItem(index, item); }
        public bool Remove(T item) { int i = items.IndexOf(item); if (i < 0) return false; RemoveItem(i); return true; }
        public void RemoveAt(int index) { RemoveItem(index); }
        protected IList<T> Items { get { return items; } }
        protected virtual void ClearItems() { items.Clear(); }
        protected virtual void InsertItem(int index, T item) { items.Insert(index, item); }
        protected virtual void RemoveItem(int index) { items.RemoveAt(index); }
        protected virtual void SetItem(int index, T item) { items[index] = item; }
        public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)items).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }

    public class ReadOnlyCollection<T> : IList<T>, IReadOnlyList<T>
    {
        private readonly IList<T> list;
        public ReadOnlyCollection(IList<T> list) { if (list == null) throw new ArgumentNullException("list"); this.list = list; }
        public int Count { get { return list.Count; } }
        public bool IsReadOnly { get { return true; } }
        public T this[int index] { get { return list[index]; } set { throw new NotSupportedException("Collection is read-only."); } }
        public bool Contains(T item) { return list.Contains(item); }
        public void CopyTo(T[] array, int index) { list.CopyTo(array, index); }
        public int IndexOf(T item) { return list.IndexOf(item); }
        void ICollection<T>.Add(T item) { throw new NotSupportedException("Collection is read-only."); }
        void ICollection<T>.Clear() { throw new NotSupportedException("Collection is read-only."); }
        void IList<T>.Insert(int index, T item) { throw new NotSupportedException("Collection is read-only."); }
        bool ICollection<T>.Remove(T item) { throw new NotSupportedException("Collection is read-only."); }
        void IList<T>.RemoveAt(int index) { throw new NotSupportedException("Collection is read-only."); }
        public IEnumerator<T> GetEnumerator() { return list.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }
}

// ---- attributes that only carry metadata
namespace System.Reflection
{
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyCompanyAttribute : Attribute { public AssemblyCompanyAttribute(string company) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyCopyrightAttribute : Attribute { public AssemblyCopyrightAttribute(string copyright) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyCultureAttribute : Attribute { public AssemblyCultureAttribute(string culture) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyDescriptionAttribute : Attribute { public AssemblyDescriptionAttribute(string description) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyProductAttribute : Attribute { public AssemblyProductAttribute(string product) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyTitleAttribute : Attribute { public AssemblyTitleAttribute(string title) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyTrademarkAttribute : Attribute { public AssemblyTrademarkAttribute(string trademark) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class AssemblyVersionAttribute : Attribute { public AssemblyVersionAttribute(string version) { } }
}
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly)] public class CompilationRelaxationsAttribute : Attribute { public CompilationRelaxationsAttribute(int relaxations) { } }
    [AttributeUsage(AttributeTargets.Assembly)] public sealed class RuntimeCompatibilityAttribute : Attribute { public RuntimeCompatibilityAttribute() { } public bool WrapNonExceptionThrows { get; set; } }
}
namespace System.Runtime.InteropServices
{
    public enum LayoutKind { Sequential = 0, Explicit = 2, Auto = 3 }
    [AttributeUsage(AttributeTargets.All)] public sealed class ComVisibleAttribute : Attribute { public ComVisibleAttribute(bool visibility) { } }
    [AttributeUsage(AttributeTargets.All)] public sealed class GuidAttribute : Attribute { public GuidAttribute(string guid) { } }
    [AttributeUsage(AttributeTargets.Parameter)] public sealed class OutAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)] public sealed class StructLayoutAttribute : Attribute { public StructLayoutAttribute(LayoutKind layoutKind) { } public int Pack; public int Size; }
}
namespace System.Diagnostics
{
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Module)]
    public sealed class DebuggableAttribute : Attribute
    {
        [Flags] public enum DebuggingModes { None = 0, Default = 1, DisableOptimizations = 256, IgnoreSymbolStoreSequencePoints = 2, EnableEditAndContinue = 4 }
        public DebuggableAttribute(DebuggingModes modes) { }
        public DebuggableAttribute(bool isJITTrackingEnabled, bool isJITOptimizerDisabled) { }
    }
    [AttributeUsage(AttributeTargets.All)] public sealed class DebuggerNonUserCodeAttribute : Attribute { }
}
namespace System.CodeDom.Compiler
{
    [AttributeUsage(AttributeTargets.All)] public sealed class GeneratedCodeAttribute : Attribute { public GeneratedCodeAttribute(string tool, string version) { } }
}
namespace System.ComponentModel
{
    public enum EditorBrowsableState { Always = 0, Never = 1, Advanced = 2 }
    [AttributeUsage(AttributeTargets.All)] public sealed class EditorBrowsableAttribute : Attribute { public EditorBrowsableAttribute(EditorBrowsableState state) { } }
}
