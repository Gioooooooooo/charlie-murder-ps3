// List<T>, Dictionary<K,V>, Queue<T>, Stack<T>, HashSet<T>: the members the game uses
// (Add/Insert/Remove/indexers/TryGetValue/ContainsKey/Values/Keys/ToArray), foreach over the
// struct enumerators (constrained. Dispose in finally), modification during enumeration,
// enumeration order after removals, value-type and struct keys, sorting.
using System;
using System.Collections.Generic;

struct Key : IEquatable<Key>
{
    public int A, B;
    public Key(int a, int b) { A = a; B = b; }
    public bool Equals(Key o) { return A == o.A && B == o.B; }
    public override bool Equals(object o) { return o is Key && Equals((Key)o); }
    public override int GetHashCode() { return A * 31 + B; }
    public override string ToString() { return A + "/" + B; }
}

class Item { public string Name; public int Score; public Item(string n, int s) { Name = n; Score = s; } }

class Program
{
    static void Main()
    {
        var list = new List<int>();
        for (int i = 0; i < 10; i++) list.Add(i * i);
        list.Insert(0, -1); list.Insert(5, 1000); list.RemoveAt(2); list.Remove(49); list.Remove(12345);
        Console.WriteLine(list.Count + ": " + string.Join(",", list) + " contains 64: " + list.Contains(64) + " idx " + list.IndexOf(1000));
        int sum = 0; foreach (var v in list) sum += v; Console.WriteLine("sum " + sum);
        list[0] = 5; list.Sort(); Console.WriteLine(string.Join(",", list.ToArray()));
        list.Reverse(); Console.WriteLine(list[0] + " " + list[list.Count - 1]);
        try { Console.WriteLine(list[list.Count]); } catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.Message); }
        try { foreach (var v in list) if (v == 64) list.Add(1); } catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        list.RemoveAll(v => v > 50);
        Console.WriteLine(string.Join(",", list) + " find " + list.Find(v => v > 10) + " exists " + list.Exists(v => v == 16) + " all " + list.TrueForAll(v => v >= 0));
        list.Clear(); Console.WriteLine(list.Count);

        var items = new List<Item> { new Item("b", 5), new Item("a", 9), new Item("c", 1), new Item("d", 7) };
        items.Sort((p, q) => p.Score.CompareTo(q.Score));
        foreach (var it in items) Console.Write(it.Name + it.Score + " ");
        Console.WriteLine();
        items.Sort((p, q) => string.CompareOrdinal(p.Name, q.Name));
        Console.WriteLine(items[0].Name + items[3].Name + " " + items.FindIndex(i => i.Name == "c"));
        var structs = new List<Key> { new Key(1, 2), new Key(3, 4) };
        structs.Add(new Key(5, 6));
        Console.WriteLine(structs.Contains(new Key(3, 4)) + " " + structs.IndexOf(new Key(5, 6)) + " " + structs[2]);
        var nestedList = new List<List<string>> { new List<string> { "a" }, new List<string> { "b", "c" } };
        Console.WriteLine(nestedList[1][1] + nestedList.Count);

        var d = new Dictionary<string, int>();
        d.Add("one", 1); d.Add("two", 2); d["three"] = 3; d["two"] = 22;
        foreach (var kv in d) Console.Write(kv.Key + "=" + kv.Value + " ");
        Console.WriteLine(d.Count);
        int val;
        Console.WriteLine(d.TryGetValue("two", out val) + " " + val + " " + d.TryGetValue("four", out val) + " " + val + " " + d.ContainsKey("one") + " " + d.ContainsKey("zero"));
        try { d.Add("one", 11); } catch (ArgumentException e) { Console.WriteLine(e.Message); }
        try { Console.WriteLine(d["missing"]); } catch (KeyNotFoundException e) { Console.WriteLine(e.Message); }
        d.Remove("one"); d.Add("four", 4); d.Add("five", 5); d.Remove("three"); d["six"] = 6;
        foreach (var kv in d) Console.Write(kv + " ");
        Console.WriteLine();
        foreach (var k in d.Keys) Console.Write(k + ";");
        foreach (var v in d.Values) Console.Write(v + ";");
        Console.WriteLine();

        var di = new Dictionary<int, List<string>>();
        for (int i = 0; i < 1000; i++)
        {
            List<string> bucket;
            if (!di.TryGetValue(i % 37, out bucket)) { bucket = new List<string>(); di.Add(i % 37, bucket); }
            bucket.Add("v" + i);
        }
        int total = 0; foreach (var kv in di) total += kv.Value.Count;
        Console.WriteLine(di.Count + " " + total + " " + di[36][0] + " " + di[0][27]);
        for (int i = 0; i < 37; i += 2) di.Remove(i);
        Console.WriteLine(di.Count + " " + di.ContainsKey(2) + " " + di.ContainsKey(3));
        var dk = new Dictionary<Key, string>();
        dk[new Key(1, 1)] = "a"; dk[new Key(2, 3)] = "b"; dk[new Key(1, 1)] = "c";
        Console.WriteLine(dk.Count + " " + dk[new Key(1, 1)] + " " + dk.ContainsKey(new Key(3, 2)));
        var de = new Dictionary<char, double>(); de['x'] = 1.5; de['y'] = -2;
        foreach (var v in de.Values) Console.Write(v + " ");
        Console.WriteLine();
        try { foreach (var kv in d) d["seven"] = 7; } catch (InvalidOperationException) { Console.WriteLine("dictionary modified"); }

        var q = new Queue<int>();
        for (int i = 0; i < 10; i++) q.Enqueue(i);
        int qs = 0; while (q.Count > 3) qs += q.Dequeue();
        q.Enqueue(100);
        Console.WriteLine(qs + " " + q.Peek() + " " + q.Count + " " + string.Join(",", q.ToArray()));
        var st = new Stack<string>();
        st.Push("a"); st.Push("b"); st.Push("c");
        Console.WriteLine(st.Pop() + st.Peek() + st.Count);
        try { new Stack<int>().Pop(); } catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        var hs = new HashSet<string>();
        Console.WriteLine(hs.Add("x") + " " + hs.Add("y") + " " + hs.Add("x") + " " + hs.Count + " " + hs.Contains("y"));
        IList<int> ilist = new List<int> { 3, 1, 2 };
        ICollection<int> icoll = ilist;
        IEnumerable<int> ienum = ilist;
        icoll.Add(9);
        int es = 0; foreach (var v in ienum) es += v;
        Console.WriteLine(ilist.Count + " " + ilist[3] + " " + es + " " + icoll.Contains(2));
    }
}
