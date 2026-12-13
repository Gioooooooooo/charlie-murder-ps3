// GC stress: allocates several hundred MB in total (the runner sets a 256 KB collection
// threshold, so thousands of collections run) while a live tree, a ring buffer of arrays,
// strings and a linked list must survive intact. Checksums are compared with .NET.
using System;

class Tree
{
    public Tree Left, Right; public int Value; public string Label;
    public static Tree Build(int depth, int seed)
    {
        var t = new Tree { Value = seed };
        if (depth > 0) { t.Left = Build(depth - 1, seed * 2 + 1); t.Right = Build(depth - 1, seed * 2 + 2); }
        else t.Label = "leaf" + seed;
        return t;
    }
    public long Sum() { long s = Value; if (Left != null) s += Left.Sum(); if (Right != null) s += Right.Sum(); return s; }
    public int Leaves() { return Left == null ? Label.Length : Left.Leaves() + Right.Leaves(); }
}

struct Pair { public object A; public int B; public string C; }

class Link { public Link Next; public byte[] Payload; public int Id; }

class Program
{
    static Tree keep;
    static Pair[] pairs;

    static long Churn(int rounds)
    {
        long check = 0;
        for (int r = 0; r < rounds; r++)
        {
            var tmp = new int[64];
            tmp[r & 63] = r;
            check += tmp[r & 63];
            var s = "s" + r;
            check += s.Length;
            object box = r;
            check += (int)box & 1;
        }
        return check;
    }

    static void Main()
    {
        keep = Tree.Build(12, 1);               // 8191 nodes, 4096 leaf strings
        long expectSum = keep.Sum(); int expectLeaves = keep.Leaves();
        pairs = new Pair[1000];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = new Pair { A = new int[] { i }, B = i, C = "p" + i };

        var ring = new byte[256][];
        Link head = null;
        long total = 0;
        for (int iter = 0; iter < 200000; iter++)
        {
            var buf = new byte[(iter % 1024) + 16];
            buf[0] = (byte)iter; buf[buf.Length - 1] = (byte)(iter >> 8);
            ring[iter & 255] = buf;
            total += buf.Length;
            if (iter % 50 == 0) head = new Link { Next = head, Payload = new byte[32], Id = iter };
            if (iter % 5000 == 0)
            {
                var garbage = Tree.Build(8, iter);
                total += garbage.Sum() & 0xFF;
            }
        }
        total += Churn(300000);

        int ringCheck = 0;
        for (int i = 0; i < 256; i++) ringCheck += ring[i][0] + ring[i][ring[i].Length - 1] + ring[i].Length;
        int links = 0; long idSum = 0;
        for (var l = head; l != null; l = l.Next) { links++; idSum += l.Id + l.Payload.Length; }
        long pairSum = 0;
        for (int i = 0; i < pairs.Length; i++) pairSum += ((int[])pairs[i].A)[0] + pairs[i].B + pairs[i].C.Length;

        Console.WriteLine("allocated bytes (approx) " + total);
        Console.WriteLine("tree " + (keep.Sum() == expectSum) + " " + keep.Sum() + " leaves " + (keep.Leaves() == expectLeaves));
        Console.WriteLine("ring " + ringCheck);
        Console.WriteLine("links " + links + " " + idSum);
        Console.WriteLine("pairs " + pairSum);
        GC.Collect();
        Console.WriteLine("after collect " + keep.Left.Right.Left.Value + " " + pairs[999].C + " " + head.Id);
    }
}
