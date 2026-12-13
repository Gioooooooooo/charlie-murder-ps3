// Interfaces: dispatch through interface maps, explicit implementations, interface
// inheritance, the same interface method implemented in a base class, re-implementation
// in a derived class, interfaces on structs (boxing + constrained calls), IComparable.
using System;
using System.Collections.Generic;

interface IAnimal { string Speak(); int Legs { get; } }
interface IPet : IAnimal { string Owner { get; } }
interface IReset { void Reset(); }
interface ICounter { int Count { get; } void Bump(); }

class Dog : IPet
{
    public string Speak() { return "Woof"; }
    public int Legs { get { return 4; } }
    public string Owner { get { return "Ann"; } }
}

class Robot : IAnimal, IReset
{
    int resets;
    string IAnimal.Speak() { return "Beep" + resets; }
    int IAnimal.Legs { get { return 0; } }
    void IReset.Reset() { resets++; }
    public string Speak() { return "public speak"; }
}

class BaseImpl : IReset { public string Log = ""; public void Reset() { Log += "base;"; } }
class DerivedReimpl : BaseImpl, IReset { public new void Reset() { Log += "derived;"; } }
class DerivedNoReimpl : BaseImpl { public new void Reset() { Log += "hidden;"; } }

class VirtualImpl : IAnimal { public virtual string Speak() { return "virtual base"; } public int Legs { get { return 2; } } }
class VirtualOverride : VirtualImpl { public override string Speak() { return "virtual override"; } }

struct StructCounter : ICounter
{
    int n;
    public int Count { get { return n; } }
    public void Bump() { n++; }
}

class Version : IComparable<Version>, IComparable
{
    public int Major, Minor;
    public Version(int a, int b) { Major = a; Minor = b; }
    public int CompareTo(Version o) { return Major != o.Major ? Major.CompareTo(o.Major) : Minor.CompareTo(o.Minor); }
    public int CompareTo(object o) { return CompareTo((Version)o); }
    public override string ToString() { return Major + "." + Minor; }
}

class Program
{
    static void BumpTwice<T>(ref T c) where T : ICounter { c.Bump(); c.Bump(); }
    static int CountOf<T>(T c) where T : ICounter { return c.Count; }

    static void Main()
    {
        IAnimal[] zoo = { new Dog(), new Robot(), new VirtualImpl(), new VirtualOverride() };
        foreach (var a in zoo) Console.WriteLine(a.Speak() + " " + a.Legs + " " + (a is IPet) + " " + (a is IReset));
        IPet pet = new Dog();
        Console.WriteLine(pet.Owner + " " + pet.Speak());
        var r = new Robot();
        ((IReset)r).Reset(); ((IReset)r).Reset();
        Console.WriteLine(r.Speak() + " / " + ((IAnimal)r).Speak());

        var d1 = new DerivedReimpl(); ((IReset)d1).Reset(); d1.Reset(); ((BaseImpl)d1).Reset();
        var d2 = new DerivedNoReimpl(); ((IReset)d2).Reset(); d2.Reset();
        Console.WriteLine(d1.Log + " | " + d2.Log);

        var sc = new StructCounter();
        sc.Bump();
        ICounter boxed = sc;
        boxed.Bump(); boxed.Bump();
        Console.WriteLine(sc.Count + " " + boxed.Count);
        BumpTwice(ref sc);
        Console.WriteLine(sc.Count + " " + CountOf(sc) + " " + CountOf(boxed));

        object o = new Dog();
        IReset maybe = o as IReset;
        Console.WriteLine(maybe == null);
        try { var bad = (IReset)o; Console.WriteLine(bad); } catch (InvalidCastException) { Console.WriteLine("Dog is not IReset"); }

        var versions = new List<Version> { new Version(1, 10), new Version(1, 2), new Version(0, 9), new Version(2, 0) };
        versions.Sort();
        Console.WriteLine(string.Join(" ", versions));
        IComparable<Version> cv = versions[0];
        Console.WriteLine(cv.CompareTo(versions[1]) + " " + ((IComparable)versions[3]).CompareTo(versions[0]));
        IComparable ci = 5;
        Console.WriteLine(ci.CompareTo(3) + " " + ((IComparable<string>)"b").CompareTo("a") + " " + ((IEquatable<int>)7).Equals(7));
        IDisposable disp = new List<int>.Enumerator();
        disp.Dispose();
        Console.WriteLine("ok");
    }
}
