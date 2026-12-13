// The BCL pieces the game uses beyond collections: BinaryWriter/BinaryReader over a
// FileStream and a MemoryStream (little-endian on every host), File/Path, TimeSpan,
// DateTime intervals, ObjectModel collections, Math on floats, seeded Random.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

class Program
{
    static void Main()
    {
        string path = "cil2c_io_test.bin";
        using (var w = new BinaryWriter(File.Open(path, FileMode.Create, FileAccess.Write)))
        {
            w.Write(true); w.Write((byte)200); w.Write((sbyte)-5); w.Write((short)-1234); w.Write(123456789);
            w.Write(-9876543210L); w.Write(3.25f); w.Write(-0.1); w.Write("hello, save file"); w.Write(ulong.MaxValue);
            w.Write(new string('x', 300));
        }
        Console.WriteLine(File.Exists(path) + " " + File.Exists("no_such_file.bin"));
        using (var r = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read)))
        {
            Console.WriteLine(r.ReadBoolean() + " " + r.ReadByte() + " " + r.ReadSByte() + " " + r.ReadInt16() + " " + r.ReadInt32());
            Console.WriteLine(r.ReadInt64() + " " + r.ReadSingle() + " " + r.ReadDouble() + " [" + r.ReadString() + "] " + r.ReadUInt64());
            Console.WriteLine(r.ReadString().Length + " " + r.BaseStream.Position + " " + r.BaseStream.Length);
            try { r.ReadInt32(); } catch (EndOfStreamException e) { Console.WriteLine(e.Message); }
        }
        byte[] raw = File.ReadAllBytes(path);
        Console.WriteLine(raw.Length + " " + raw[0] + " " + raw[1] + " " + raw[3] + " " + raw[4] + " " + raw[5]);
        try { File.Open("no_such_file.bin", FileMode.Open, FileAccess.Read); } catch (FileNotFoundException) { Console.WriteLine("FileNotFoundException"); }

        var ms = new MemoryStream();
        var mw = new BinaryWriter(ms);
        mw.Write(0x01020304); mw.Write("ok");
        var bytes = ms.ToArray();
        Console.WriteLine(bytes.Length + " " + bytes[0] + " " + bytes[3] + " " + new BinaryReader(new MemoryStream(bytes)).ReadInt32());

        Console.WriteLine(Path.GetFileNameWithoutExtension("Content/Levels/level01.xnb") + " " + Path.GetExtension("a/b.c.txt") + " " + Path.GetFileName("x\\y\\z.dat") + " " + Path.Combine("dir", "file").Length);   // separator is host-specific
        var ts = new TimeSpan(12345678901L);
        Console.WriteLine(ts.Milliseconds + " " + ts.Seconds + " " + ts.TotalSeconds + " " + TimeSpan.FromSeconds(1.5).Ticks + " " + (ts > TimeSpan.Zero));
        var t0 = DateTime.UtcNow;
        long spin = 0; for (int i = 0; i < 100000; i++) spin += i;
        var dt = DateTime.UtcNow - t0;
        Console.WriteLine((dt.Ticks >= 0) + " " + (DateTime.UtcNow.Ticks > 0) + " " + spin);

        var col = new Collection<string>();
        col.Add("a"); col.Add("b"); col.Insert(0, "z");
        var ro = new ReadOnlyCollection<string>(new List<string>(col));
        Console.WriteLine(col.Count + " " + col[0] + " " + ro.Count + " " + ro[2] + " " + ro.Contains("b"));
        foreach (var s in ro) Console.Write(s);
        Console.WriteLine();
        Console.WriteLine(Math.Max(1.5f, 2.5f) + " " + Math.Min(-1f, 3f) + " " + Math.Abs(-2.5f) + " " + Math.Round(2.5) + " " + Math.Atan(1.0) + " " + Math.Log(Math.E) + " " + Math.Max(3, 7));
        var rnd = new Random(42);
        for (int i = 0; i < 5; i++) Console.Write(rnd.Next(1000) + " ");
        Console.WriteLine(rnd.NextDouble());
    }
}
