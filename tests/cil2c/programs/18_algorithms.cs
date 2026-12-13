// Mixed workload, game-like: a tiny entity simulation with structs, lists, dictionaries,
// virtual update methods, float math, a seeded Random (same sequence as .NET), sorting,
// a sieve, string building and a binary-trees GC benchmark.
using System;
using System.Collections.Generic;
using System.Text;

struct V2 { public float X, Y; public V2(float x, float y) { X = x; Y = y; } public static V2 operator +(V2 a, V2 b) { return new V2(a.X + b.X, a.Y + b.Y); } public static V2 operator *(V2 a, float s) { return new V2(a.X * s, a.Y * s); } }

abstract class Entity
{
    public int Id; public V2 Pos, Vel; public bool Dead;
    public abstract void Update(float dt, List<Entity> world);
}
class Bullet : Entity
{
    public float Life = 2f;
    public override void Update(float dt, List<Entity> world) { Pos = Pos + Vel * dt; Life -= dt; if (Life <= 0) Dead = true; }
}
class Enemy : Entity
{
    public int Hp = 3;
    public override void Update(float dt, List<Entity> world)
    {
        Pos = Pos + Vel * dt;
        if (Pos.X < 0 || Pos.X > 100) Vel.X = -Vel.X;
        foreach (var e in world)
        {
            var b = e as Bullet;
            if (b == null || b.Dead) continue;
            float dx = b.Pos.X - Pos.X, dy = b.Pos.Y - Pos.Y;
            if (dx * dx + dy * dy < 4f) { b.Dead = true; if (--Hp <= 0) Dead = true; }
        }
    }
}

class Program
{
    class TreeNode { public TreeNode L, R; }
    static TreeNode Make(int d) { var n = new TreeNode(); if (d > 0) { n.L = Make(d - 1); n.R = Make(d - 1); } return n; }
    static int Check(TreeNode n) { return n.L == null ? 1 : 1 + Check(n.L) + Check(n.R); }

    static void Main()
    {
        var rng = new Random(1234);
        Console.WriteLine(rng.Next() + " " + rng.Next(100) + " " + rng.Next(-50, 50) + " " + rng.NextDouble());
        var world = new List<Entity>();
        int nextId = 0;
        for (int i = 0; i < 20; i++) world.Add(new Enemy { Id = nextId++, Pos = new V2(rng.Next(100), rng.Next(100)), Vel = new V2(rng.Next(-5, 6), 0) });
        var kills = new Dictionary<int, int>();
        for (int frame = 0; frame < 300; frame++)
        {
            if (frame % 3 == 0) world.Add(new Bullet { Id = nextId++, Pos = new V2(rng.Next(100), 0), Vel = new V2(0, 60) });
            for (int i = 0; i < world.Count; i++) world[i].Update(1f / 60f, world);
            for (int i = world.Count - 1; i >= 0; i--)
                if (world[i].Dead)
                {
                    if (world[i] is Enemy) { int k; kills.TryGetValue(frame / 100, out k); kills[frame / 100] = k + 1; }
                    world.RemoveAt(i);
                }
        }
        int enemies = 0, bullets = 0;
        foreach (var e in world) { if (e is Enemy) enemies++; else bullets++; }
        var sbk = new StringBuilder();
        foreach (var kv in kills) sbk.Append(kv.Key).Append(':').Append(kv.Value).Append(' ');
        Console.WriteLine("enemies " + enemies + " bullets " + bullets + " kills " + sbk + "ids " + nextId);
        world.Sort((a, b) => a.Id.CompareTo(b.Id));
        Console.WriteLine(world.Count > 0 ? world[0].Id + " " + world[world.Count - 1].Id : "empty");

        const int N = 100000;
        var composite = new bool[N + 1];
        int primes = 0; long psum = 0;
        for (int i = 2; i <= N; i++)
        {
            if (composite[i]) continue;
            primes++; psum += i;
            for (long j = (long)i * i; j <= N; j += i) composite[j] = true;
        }
        Console.WriteLine(primes + " " + psum);

        var words = new List<string>();
        for (int i = 0; i < 500; i++) words.Add(((i * 7919) % 1000).ToString("D4"));
        words.Sort(string.CompareOrdinal);
        var freq = new Dictionary<char, int>();
        foreach (var w in words) foreach (var ch in w) { int c; freq.TryGetValue(ch, out c); freq[ch] = c + 1; }
        var keys = new List<char>(freq.Keys); keys.Sort();
        var sb = new StringBuilder();
        foreach (var k in keys) sb.Append(k).Append('=').Append(freq[k]).Append(',');
        Console.WriteLine(words[0] + " " + words[499] + " " + sb);

        int maxDepth = 14;
        var longLived = Make(maxDepth);
        long checks = 0;
        for (int d = 4; d <= maxDepth; d += 2)
        {
            int iters = 1 << (maxDepth - d + 4);
            for (int i = 0; i < iters; i++) checks += Check(Make(d));
        }
        Console.WriteLine("trees " + checks + " long lived " + Check(longLived));

        double x = 0.5;
        for (int i = 0; i < 1000; i++) x = 3.9 * x * (1 - x);
        float angle = 0; V2 p = new V2(1, 0);
        for (int i = 0; i < 360; i++) { angle += 0.0174532925f; p = new V2((float)Math.Cos(angle), (float)Math.Sin(angle)); }
        Console.WriteLine(x.ToString("F6") + " " + p.X.ToString("F4") + " " + p.Y.ToString("F4"));
    }
}
