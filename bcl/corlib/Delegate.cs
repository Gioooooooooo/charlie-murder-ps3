// Delegates. A delegate object is { header, _target, _methodPtr, _invocationList, _invocationCount }.
// cil2c implements `newobj D::.ctor(object, native int)` (stores target + C function pointer)
// and synthesizes D::Invoke: a multicast delegate (non-null _invocationList) invokes every
// element in order; otherwise the function is called with _target as first argument when the
// target is non-null (instance methods, closed static methods) or without it (static methods).
// The field names are known to cil2c (Compiler.DelegateField).
using Cil2C.Runtime;

namespace System
{
    public interface IAsyncResult { bool IsCompleted { get; } }
    public delegate void AsyncCallback(IAsyncResult ar);

    public abstract class Delegate : ICloneable
    {
        internal object _target;
        internal IntPtr _methodPtr;
        internal object[] _invocationList;
        internal int _invocationCount;

        public object Target { get { return _invocationList != null ? ((Delegate)_invocationList[_invocationCount - 1])._target : _target; } }

        public virtual object Clone() { return MemberwiseClone(); }

        private int Count { get { return _invocationList == null ? 1 : _invocationCount; } }
        private Delegate At(int i) { return _invocationList == null ? this : (Delegate)_invocationList[i]; }

        public static Delegate Combine(Delegate a, Delegate b)
        {
            if ((object)a == null) return b;
            if ((object)b == null) return a;
            if (!RT.SameType(a, b)) throw new ArgumentException("Delegates must be of the same type.");
            int na = a.Count, nb = b.Count;
            object[] list = new object[na + nb];
            for (int i = 0; i < na; i++) list[i] = a.At(i);
            for (int i = 0; i < nb; i++) list[na + i] = b.At(i);
            Delegate r = (Delegate)a.MemberwiseClone();
            r._invocationList = list;
            r._invocationCount = na + nb;
            return r;
        }

        public static Delegate Combine(params Delegate[] delegates)
        {
            Delegate r = null;
            if (delegates != null) for (int i = 0; i < delegates.Length; i++) r = Combine(r, delegates[i]);
            return r;
        }

        public static Delegate Remove(Delegate source, Delegate value)
        {
            if ((object)source == null) return null;
            if ((object)value == null) return source;
            if (!RT.SameType(source, value)) throw new ArgumentException("Delegates must be of the same type.");
            int ns = source.Count, nv = value.Count;
            for (int i = ns - nv; i >= 0; i--)
            {
                bool match = true;
                for (int j = 0; j < nv && match; j++) match = source.At(i + j).SingleEquals(value.At(j));
                if (!match) continue;
                int n = ns - nv;
                if (n == 0) return null;
                if (n == 1) return i == 0 ? source.At(ns - 1) : source.At(0);
                object[] list = new object[n];
                int k = 0;
                for (int j = 0; j < ns; j++) if (j < i || j >= i + nv) list[k++] = source.At(j);
                Delegate r = (Delegate)source.MemberwiseClone();
                r._invocationList = list;
                r._invocationCount = n;
                return r;
            }
            return source;
        }

        public static Delegate RemoveAll(Delegate source, Delegate value)
        {
            Delegate d;
            do { d = source; source = Remove(source, value); } while (!ReferenceEquals(d, source) && source != null);
            return source;
        }

        private bool SingleEquals(Delegate d) { return (object)_target == (object)d._target && _methodPtr == d._methodPtr; }

        public override bool Equals(object obj)
        {
            Delegate d = obj as Delegate;
            if ((object)d == null || !RT.SameType(this, d)) return false;
            int n = Count;
            if (n != d.Count) return false;
            for (int i = 0; i < n; i++) if (!At(i).SingleEquals(d.At(i))) return false;
            return true;
        }
        public override int GetHashCode() { return _methodPtr.GetHashCode(); }

        public static bool operator ==(Delegate d1, Delegate d2) { return (object)d1 == null ? (object)d2 == null : d1.Equals(d2); }
        public static bool operator !=(Delegate d1, Delegate d2) { return !(d1 == d2); }

        public Delegate[] GetInvocationList()
        {
            int n = Count;
            Delegate[] r = new Delegate[n];
            for (int i = 0; i < n; i++) r[i] = At(i);
            return r;
        }
    }

    public abstract class MulticastDelegate : Delegate
    {
        public static bool operator ==(MulticastDelegate d1, MulticastDelegate d2) { return (Delegate)d1 == (Delegate)d2; }
        public static bool operator !=(MulticastDelegate d1, MulticastDelegate d2) { return (Delegate)d1 != (Delegate)d2; }
        public override bool Equals(object obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }

    public delegate void Action();
    public delegate void Action<in T>(T obj);
    public delegate void Action<in T1, in T2>(T1 arg1, T2 arg2);
    public delegate void Action<in T1, in T2, in T3>(T1 arg1, T2 arg2, T3 arg3);
    public delegate void Action<in T1, in T2, in T3, in T4>(T1 arg1, T2 arg2, T3 arg3, T4 arg4);
    public delegate TResult Func<out TResult>();
    public delegate TResult Func<in T, out TResult>(T arg);
    public delegate TResult Func<in T1, in T2, out TResult>(T1 arg1, T2 arg2);
    public delegate TResult Func<in T1, in T2, in T3, out TResult>(T1 arg1, T2 arg2, T3 arg3);
    public delegate TResult Func<in T1, in T2, in T3, in T4, out TResult>(T1 arg1, T2 arg2, T3 arg3, T4 arg4);
    public delegate bool Predicate<in T>(T obj);
    public delegate int Comparison<in T>(T x, T y);
    public delegate TOutput Converter<in TInput, out TOutput>(TInput input);

    public class EventArgs { public static readonly EventArgs Empty = new EventArgs(); }
    public delegate void EventHandler(object sender, EventArgs e);
    public delegate void EventHandler<TEventArgs>(object sender, TEventArgs e);
}

namespace System.Threading
{
    public delegate void ThreadStart();
    public delegate void ParameterizedThreadStart(object obj);
}
