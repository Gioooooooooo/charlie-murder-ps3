// Delegates: static, instance, closures (display classes), cached static lambdas, virtual
// methods (ldvirtftn), struct instance methods (boxed target), generic delegates,
// multicast (+=, -=), events with the Interlocked.CompareExchange accessor pattern.
using System;
using System.Collections.Generic;

delegate int BinOp(int a, int b);
delegate void Notify(string msg);

class Calc
{
    public int Bias;
    public int Add(int a, int b) { return a + b + Bias; }
    public static int Mul(int a, int b) { return a * b; }
    public virtual string Who() { return "Calc"; }
}
class SubCalc : Calc { public override string Who() { return "SubCalc"; } }

struct Counter
{
    public int N;
    public int Next() { return ++N; }
    public override string ToString() { return "Counter" + N; }
}

class Publisher
{
    public event Notify Changed;
    public event EventHandler<EventArgs> Plain;
    public void Raise(string m) { if (Changed != null) Changed(m); }
    public void RaisePlain() { var h = Plain; if (h != null) h(this, EventArgs.Empty); }
}

class Program
{
    static string log = "";
    static void A(string m) { log += "A(" + m + ")"; }
    static void B(string m) { log += "B(" + m + ")"; }
    static int Apply(BinOp op, int x, int y) { return op(x, y); }
    static Func<int, int> MakeAdder(int n) { return x => x + n; }
    static Func<int> MakeCounter() { int c = 0; return () => ++c; }

    static void Main()
    {
        var calc = new Calc { Bias = 100 };
        BinOp add = calc.Add, mul = Calc.Mul, sub = (a, b) => a - b;
        Console.WriteLine(Apply(add, 2, 3) + " " + Apply(mul, 4, 5) + " " + Apply(sub, 10, 4) + " " + add.Invoke(1, 1));
        calc.Bias = 0;
        Console.WriteLine(add(2, 3) + " " + (add.Target == calc) + " " + (mul.Target == null));

        var add5 = MakeAdder(5); var add10 = MakeAdder(10);
        Console.WriteLine(add5(1) + " " + add10(1) + " " + add5(add10(100)));
        var c1 = MakeCounter(); var c2 = MakeCounter();
        c1(); c1();
        Console.WriteLine(c1() + " " + c2());

        Calc sc = new SubCalc();
        Func<string> who = sc.Who;
        Func<string> baseWho = new Calc().Who;
        Console.WriteLine(who() + " " + baseWho());

        var counter = new Counter { N = 10 };
        Func<int> next = counter.Next;
        Console.WriteLine(next() + " " + next() + " " + counter.N);
        Func<string> cs = counter.ToString;
        Console.WriteLine(cs());

        Func<double, double, double> hyp = (x, y) => Math.Sqrt(x * x + y * y);
        Action<string> print = s => Console.WriteLine("print: " + s);
        Predicate<int> even = n => n % 2 == 0;
        Comparison<string> byLen = (x, y) => x.Length - y.Length;
        print(hyp(3, 4).ToString());
        Console.WriteLine(even(4) + " " + even(7) + " " + byLen("aaa", "b"));
        Converter<int, string> conv = n => "<" + n + ">";
        Console.WriteLine(string.Join("", new List<int> { 1, 2, 3 }.ConvertAll(conv)));

        Notify n1 = A; n1 += B; n1 += A;
        n1("x");
        Console.WriteLine(log);
        log = "";
        n1 -= A;
        n1("y");
        Console.WriteLine(log + " " + n1.GetInvocationList().Length);
        log = "";
        n1 -= B; n1 -= A;
        Console.WriteLine(n1 == null);

        var pub = new Publisher();
        int hits = 0;
        Notify h1 = m => hits += m.Length;
        pub.Changed += h1;
        pub.Changed += m => log += m;
        pub.Raise("hello");
        pub.Changed -= h1;
        pub.Raise("bye");
        Console.WriteLine(hits + " " + log);
        int plainCount = 0;
        pub.Plain += (s, e) => plainCount++;
        pub.Plain += (s, e) => plainCount += 10;
        pub.RaisePlain();
        Console.WriteLine(plainCount);

        var actions = new List<Action>();
        for (int i = 0; i < 3; i++) { int copy = i; actions.Add(() => Console.Write(copy + " ")); }
        foreach (var act in actions) act();
        Console.WriteLine();
        Func<int, Func<int, int>> curry = x => y => x * y;
        Console.WriteLine(curry(6)(7));
        Action recurse = null;
        int depth = 0;
        recurse = () => { if (++depth < 5) recurse(); };
        recurse();
        Console.WriteLine(depth);
        BinOp combined = (BinOp)Delegate.Combine(add, mul);
        Console.WriteLine(combined(3, 4) + " " + combined.GetInvocationList().Length);
    }
}
