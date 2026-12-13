// Classes: inheritance, virtual/override/new slots, abstract methods, base calls,
// properties, static and instance fields, casts (is/as/castclass), ToString overrides.
using System;

abstract class Shape
{
    public static int Created;
    public string Name { get; protected set; }
    protected Shape(string name) { Name = name; Created++; }
    public abstract double Area();
    public virtual string Describe() { return Name + " with area " + Area(); }
    public override string ToString() { return "Shape(" + Name + ")"; }
}

class Rect : Shape
{
    public double W, H;
    public Rect(double w, double h) : base("rect") { W = w; H = h; }
    protected Rect(string name, double w, double h) : base(name) { W = w; H = h; }
    public override double Area() { return W * H; }
}

sealed class Square : Rect
{
    public Square(double s) : base("square", s, s) { }
    public override string Describe() { return "a square! " + base.Describe(); }
}

class Circle : Shape
{
    public double R;
    public Circle(double r) : base("circle") { R = r; }
    public override double Area() { return 3.0 * R * R; }
    public override string ToString() { return "Circle r=" + R; }
}

class Base
{
    public virtual string Who() { return "Base.Who"; }
    public string NonVirtual() { return "Base.NonVirtual"; }
    public virtual string Hidden() { return "Base.Hidden"; }
}

class Derived : Base
{
    public override string Who() { return "Derived.Who"; }
    public new string NonVirtual() { return "Derived.NonVirtual"; }
    public new virtual string Hidden() { return "Derived.Hidden (new slot)"; }
}

class MoreDerived : Derived
{
    public override string Who() { return "MoreDerived.Who -> " + base.Who(); }
    public override string Hidden() { return "MoreDerived.Hidden"; }
}

class Counter
{
    private int count;
    private static int instances;
    public Counter() { instances++; }
    public int Count { get { return count; } }
    public Counter Inc() { count++; return this; }
    public static int Instances { get { return instances; } }
}

class Node
{
    public int Value; public Node Next;
    public Node(int v, Node n) { Value = v; Next = n; }
}

class Program
{
    static void Main()
    {
        Shape[] shapes = { new Rect(2, 3), new Square(4), new Circle(1.5) };
        foreach (var s in shapes)
        {
            Console.WriteLine(s.Describe());
            Console.WriteLine(s.ToString());
            Console.WriteLine(s.Name + " " + (s is Rect) + " " + (s is Square) + " " + (s as Circle != null));
        }
        Console.WriteLine("created " + Shape.Created);

        Base b = new MoreDerived();
        Console.WriteLine(b.Who()); Console.WriteLine(b.NonVirtual()); Console.WriteLine(b.Hidden());
        Derived d = (Derived)b;
        Console.WriteLine(d.NonVirtual()); Console.WriteLine(d.Hidden());
        Base b2 = new Derived();
        Console.WriteLine(b2.Hidden() + " / " + ((Derived)b2).Hidden());

        var c = new Counter();
        c.Inc().Inc().Inc();
        new Counter();
        Console.WriteLine(c.Count + " " + Counter.Instances);

        Node list = null;
        for (int i = 0; i < 5; i++) list = new Node(i * i, list);
        for (Node n = list; n != null; n = n.Next) Console.Write(n.Value + ",");
        Console.WriteLine();

        object o = "a string";
        Console.WriteLine(o is string); Console.WriteLine(o is Shape); Console.WriteLine(o as Shape == null);
        try { Shape bad = (Shape)o; Console.WriteLine(bad); }
        catch (InvalidCastException e) { Console.WriteLine("InvalidCastException: " + e.Message); }
        object boxed = 42;
        Console.WriteLine(boxed is int); Console.WriteLine(boxed is long); Console.WriteLine(boxed is object);
        Console.WriteLine(new Square(2) is Shape); Console.WriteLine(((object)new Circle(1)) is Rect);
        Console.WriteLine(o.GetHashCode() == "a string".GetHashCode());
        Console.WriteLine(o.Equals("a " + "string".Substring(0)));
        Console.WriteLine(ReferenceEquals(c, c) + " " + ReferenceEquals(c, new Counter()));
        Console.WriteLine(object.Equals(null, null) + " " + object.Equals(c, null));
    }
}
