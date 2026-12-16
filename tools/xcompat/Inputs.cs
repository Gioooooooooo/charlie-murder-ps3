using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace XCompat;

/// <summary>What a PE file is: native or managed, its assembly name and references.</summary>
public sealed class PeProbe
{
    public string Path = "";
    public bool IsPe, Managed, ILOnly, IsDll, HasPublicKey;
    public string AsmName = "", Machine = "";
    public List<(string Name, Version Version)> Refs = new();

    public static PeProbe Read(string path)
    {
        var p = new PeProbe { Path = path };
        try
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            var h = pe.PEHeaders;
            p.IsPe = true;
            p.Machine = h.CoffHeader.Machine.ToString();
            p.IsDll = (h.CoffHeader.Characteristics & Characteristics.Dll) != 0;
            if (h.CorHeader != null && pe.HasMetadata)
            {
                p.Managed = true;
                p.ILOnly = (h.CorHeader.Flags & CorFlags.ILOnly) != 0;
                var md = pe.GetMetadataReader();
                if (md.IsAssembly)
                {
                    var a = md.GetAssemblyDefinition();
                    p.AsmName = md.GetString(a.Name);
                    p.HasPublicKey = !a.PublicKey.IsNil;
                }
                foreach (var ah in md.AssemblyReferences)
                {
                    var r = md.GetAssemblyReference(ah);
                    p.Refs.Add((md.GetString(r.Name), r.Version));
                }
            }
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return p;
    }

    public bool RefersTo(Func<string, bool> pred) => Refs.Any(r => pred(r.Name));
}

public static class Bin
{
    public static uint BE32(byte[] b, int o) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o, 4));
    public static int BE16(byte[] b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o, 2));

    public static string Magic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[4];
            return fs.Read(b, 0, 4) == 4 ? Encoding.ASCII.GetString(b) : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static int RunProcess(string exe, IEnumerable<string> args, out string output, int timeoutMs = 30 * 60 * 1000)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (InvalidOperationException) { } output = "timeout"; return -1; }
        output = so.Result + se.Result;
        return p.ExitCode;
    }

    /// <summary>Runs a tool given as a path; *.py files go through `python`.</summary>
    public static int RunTool(string tool, IEnumerable<string> args, out string output)
    {
        if (tool.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            return RunProcess("python", new[] { tool }.Concat(args), out output);
        return RunProcess(tool, args, out output);
    }
}

/// <summary>Xbox 360 XEX2 header (readable without keys: only the image body is encrypted).</summary>
public static class Xex
{
    static string Ver(uint v) => $"{v >> 28}.{(v >> 24) & 0xF}.{(v >> 8) & 0xFFFF}.{v & 0xFF}";
    static string Enc(int e) => e switch { 0 => "none", 1 => "normal (AES)", _ => e.ToString() };
    static string Cmp(int c) => c switch { 0 => "none", 1 => "basic", 2 => "normal (LZX)", 3 => "delta", _ => c.ToString() };

    public static XexInfo Parse(string path)
    {
        var x = new XexInfo { File = Path.GetFileName(path), Size = new FileInfo(path).Length };
        using var fs = File.OpenRead(path);
        var head = new byte[0x18];
        if (fs.Read(head, 0, 0x18) != 0x18 || Encoding.ASCII.GetString(head, 0, 4) != "XEX2") { x.Error = "not a XEX2 file"; return x; }
        uint flags = Bin.BE32(head, 4), peOff = Bin.BE32(head, 8), count = Bin.BE32(head, 0x14);
        x.ModuleFlags = "0x" + flags.ToString("X");
        long len = Math.Min(Math.Max(peOff, 0x18 + count * 8), Math.Min(fs.Length, 64L << 20));
        var b = new byte[len];
        fs.Position = 0;
        fs.ReadExactly(b, 0, b.Length);
        for (int i = 0; i < count; i++)
        {
            int e = 0x18 + i * 8;
            if (e + 8 > b.Length) break;
            uint key = Bin.BE32(b, e), val = Bin.BE32(b, e + 4);
            try
            {
                switch (key)
                {
                    case 0x000183FF:   // original PE name
                    {
                        int size = (int)Bin.BE32(b, (int)val);
                        string s = Encoding.ASCII.GetString(b, (int)val + 4, Math.Max(0, size - 4));
                        int z = s.IndexOf('\0');
                        x.PeName = z >= 0 ? s[..z] : s;
                        break;
                    }
                    case 0x000003FF:   // base file format
                        x.Encryption = Enc(Bin.BE16(b, (int)val + 4));
                        x.Compression = Cmp(Bin.BE16(b, (int)val + 6));
                        break;
                    case 0x00040006:   // execution info
                        x.MediaId = Bin.BE32(b, (int)val).ToString("X8");
                        x.Version = Ver(Bin.BE32(b, (int)val + 4));
                        x.TitleId = Bin.BE32(b, (int)val + 12).ToString("X8");
                        break;
                    case 0x000103FF:   // import libraries
                        Imports(x, b, (int)val);
                        break;
                }
            }
            catch (ArgumentOutOfRangeException) { x.Error = $"optional header 0x{key:X8} lies outside the header"; }
        }
        x.IsXnaStub = string.Equals(x.PeName, "StubBin.dll", StringComparison.OrdinalIgnoreCase);
        return x;
    }

    static void Imports(XexInfo x, byte[] b, int off)
    {
        int strSize = (int)Bin.BE32(b, off + 4), n = (int)Bin.BE32(b, off + 8);
        var names = Encoding.ASCII.GetString(b, off + 12, strSize).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        int p = off + 12 + strSize;
        for (int i = 0; i < n; i++)
        {
            int size = (int)Bin.BE32(b, p);
            int ni = Bin.BE16(b, p + 0x24), cnt = Bin.BE16(b, p + 0x26);
            x.Imports.Add(new XexImport
            {
                Library = ni < names.Length ? names[ni] : "lib" + ni,
                Version = Ver(Bin.BE32(b, p + 0x1C)),
                MinVersion = Ver(Bin.BE32(b, p + 0x20)),
                Records = cnt,
            });
            if (size <= 0) break;
            p += size;
        }
    }

    /// <summary>
    /// (offset, length) of the first PE inside a raw XEX image, after the outer one, that has a
    /// CLI header (data directory 14): the managed assembly an XNA stub carries. Same search as
    /// tools/extract_package.py. (-1, 0) if there is none.
    /// </summary>
    public static (int Off, int Len) FindEmbeddedAssembly(byte[] img)
    {
        int off = 1;
        while (off < img.Length)
        {
            int rel = img.AsSpan(off).IndexOf("MZ"u8);
            if (rel < 0) return (-1, 0);
            off += rel;
            try
            {
                int pe = off + BinaryPrimitives.ReadInt32LittleEndian(img.AsSpan(off + 0x3C, 4));
                if (pe > off && img.AsSpan(pe, 4).SequenceEqual("PE\0\0"u8))
                {
                    int optsz = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(pe + 20, 2));
                    int opt = pe + 24;
                    int magic = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(opt, 2));
                    int dd = opt + (magic == 0x10B ? 96 : 112);
                    uint cliRva = BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(dd + 14 * 8, 4));
                    uint cliSize = BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(dd + 14 * 8 + 4, 4));
                    if (cliRva != 0 && cliSize != 0)
                    {
                        int nsec = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(pe + 6, 2));
                        int sec = opt + optsz;
                        long end = 0;
                        for (int i = 0; i < nsec; i++)
                        {
                            uint rawsize = BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(sec + i * 40 + 16, 4));
                            uint rawptr = BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(sec + i * 40 + 20, 4));
                            end = Math.Max(end, (long)rawptr + rawsize);
                        }
                        if (end > 0 && off + end <= img.Length) return (off, (int)end);
                    }
                }
            }
            catch (ArgumentOutOfRangeException) { }
            off += 2;
        }
        return (-1, 0);
    }

    /// <summary>Count of "BSJB" (CLI metadata root) signatures in an image.</summary>
    public static int CountMetadataRoots(byte[] img)
    {
        int n = 0, off = 0;
        while (true)
        {
            int rel = img.AsSpan(off).IndexOf("BSJB"u8);
            if (rel < 0) return n;
            n++; off += rel + 4;
        }
    }

    /// <summary>Unpacks a XEX with an external tool (`--raw-image OUT IN`, the contract of
    /// tools/extract_package.py) and returns the raw image path, or null.</summary>
    public static string Unpack(string xex, string tool, string work, List<string> notes)
    {
        string img = Path.Combine(work, "unpacked", Path.GetFileName(xex) + ".img");
        Directory.CreateDirectory(Path.GetDirectoryName(img));
        if (File.Exists(img) && File.GetLastWriteTimeUtc(img) >= File.GetLastWriteTimeUtc(xex)) return img;
        int rc = Bin.RunTool(tool, new[] { "--raw-image", img, xex }, out var output);
        if (rc != 0 || !File.Exists(img))
        {
            notes.Add($"XEX unpacker exit code {rc} for {Path.GetFileName(xex)}: {Trim(output)}");
            return null;
        }
        return img;
    }

    static string Trim(string s) { s = s.Replace("\r", "").Trim(); return s.Length > 300 ? s[^300..] : s; }
}

public static class Stfs
{
    public static bool IsStfs(string magic) => magic is "LIVE" or "PIRS" or "CON ";

    public static StfsInfo Read(string path)
    {
        var b = new byte[0x1000];
        using (var fs = File.OpenRead(path)) fs.ReadExactly(b, 0, b.Length);
        uint ct = Bin.BE32(b, 0x344);
        string name = Encoding.BigEndianUnicode.GetString(b, 0x411, 0x80);
        int z = name.IndexOf('\0');
        return new StfsInfo
        {
            Magic = Encoding.ASCII.GetString(b, 0, 4).Trim(),
            ContentType = $"0x{ct:X8}" + ct switch { 0x000D0000 => " (Arcade title)", 0x00007000 => " (Games on Demand)", 0x00080000 => " (Xbox 360 title demo)", 0x00000002 => " (Marketplace content)", _ => "" },
            TitleId = Bin.BE32(b, 0x360).ToString("X8"),
            DisplayName = z >= 0 ? name[..z] : name,
        };
    }

    /// <summary>Extracts with tools/stfs_extract.py (every block SHA-1 checked).</summary>
    public static bool Extract(string pkg, string outDir, string repo, List<string> notes)
    {
        string script = Path.Combine(repo, "tools", "stfs_extract.py");
        if (!File.Exists(script)) { notes.Add("tools/stfs_extract.py not found (pass --repo)"); return false; }
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any()) return true;   // already extracted
        int rc = Bin.RunProcess("python", new[] { "-I", script, pkg, outDir }, out var output);
        if (rc != 0) { notes.Add($"stfs_extract.py exit code {rc}: {output.Trim()[..Math.Min(300, output.Trim().Length)]}"); return false; }
        return true;
    }
}

/// <summary>Engine of an installed PC game folder, from marker files.</summary>
public static class Engines
{
    static bool Has(string dir, string file) => File.Exists(Path.Combine(dir, file));
    static string FindChildDir(string dir, params string[] path)
    {
        string cur = dir;
        foreach (var p in path)
        {
            var next = Directory.Exists(cur) ? Directory.EnumerateDirectories(cur).FirstOrDefault(d => string.Equals(Path.GetFileName(d), p, StringComparison.OrdinalIgnoreCase)) : null;
            if (next == null) return null;
            cur = next;
        }
        return cur;
    }

    public static (string Family, string Classification, string Framework) ManagedFamily(PeProbe p, string dir)
    {
        bool xna = p.RefersTo(n => n.StartsWith("Microsoft.Xna.Framework", StringComparison.OrdinalIgnoreCase));
        bool fna = p.RefersTo(n => n.Equals("FNA", StringComparison.OrdinalIgnoreCase));
        bool mg = p.RefersTo(n => n.StartsWith("MonoGame.Framework", StringComparison.OrdinalIgnoreCase));
        if (fna) return ("xna-pc", "XNA-family PC build (FNA)", "FNA");
        if (mg)
        {
            string v = Has(dir, "SharpDX.Direct3D11.dll") ? "MonoGame WindowsDX: SharpDX / Direct3D 11"
                : Has(dir, "SDL2.dll") ? "MonoGame DesktopGL: SDL2 / OpenGL" : "MonoGame";
            return ("xna-pc", $"XNA-family PC build ({v})", "MonoGame");
        }
        if (xna)
        {
            var xv = p.Refs.First(r => r.Name.StartsWith("Microsoft.Xna.Framework", StringComparison.OrdinalIgnoreCase)).Version;
            var cor = p.Refs.FirstOrDefault(r => r.Name == "mscorlib").Version;
            bool xdk = p.RefersTo(n => n.Equals("Microsoft.Xna.Framework.Xdk", StringComparison.OrdinalIgnoreCase));
            bool phone = p.RefersTo(n => n.StartsWith("Microsoft.Phone", StringComparison.OrdinalIgnoreCase));
            bool compact = cor != null && (cor == new Version(2, 0, 5, 0) || cor.Major == 3);
            string xnav = $"XNA {xv.Major}.{xv.Minor}";
            if (xdk) return ("xna-360", $"{xnav} game for Xbox 360 (.NET Compact Framework, mscorlib {cor})", "XNA");
            if (phone) return ("other", $"{xnav} game for Windows Phone", "XNA");
            if (compact) return ("xna-360", $"{xnav}, .NET Compact Framework profile (mscorlib {cor}): Xbox 360 or Windows Phone", "XNA");
            return ("xna-pc", $"{xnav} game for Windows (mscorlib {cor})", "XNA");
        }
        if (p.RefersTo(n => n == "UnityEngine" || n.StartsWith("UnityEngine.", StringComparison.Ordinal)))
            return ("other", "Unity script assembly", "Unity");
        return ("other", "managed program without an XNA-family reference", "");
    }

    /// <summary>
    /// Classifies a PC folder. Returns the managed entry assembly for XNA-family games.
    /// </summary>
    public static (string Family, string Classification, string Entry) Classify(string dir, List<string> ev)
    {
        var top = Directory.EnumerateFiles(dir).ToList();
        var exes = top.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        var dlls = top.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
        var probes = exes.Select(PeProbe.Read).Where(p => p.IsPe).ToList();

        // XNA family: a managed exe that references XNA, FNA or MonoGame
        var xna = probes.Where(p => p.Managed && ManagedFamily(p, dir).Family is "xna-pc" or "xna-360")
            .OrderByDescending(p => new FileInfo(p.Path).Length).ToList();
        if (xna.Count > 0)
        {
            var (fam, cls, fw) = ManagedFamily(xna[0], dir);
            ev.Add($"{Path.GetFileName(xna[0].Path)}: managed ({(xna[0].ILOnly ? "IL only" : "mixed-mode")}), references " +
                   string.Join(", ", xna[0].Refs.Where(r => Areas.IsXnaFrameworkAssembly(r.Name)).Select(r => $"{r.Name} {r.Version}")));
            foreach (var f in new[] { "FNA.dll", "MonoGame.Framework.dll", "SharpDX.Direct3D11.dll", "SDL2.dll", "FAudio.dll", "FNA3D.dll", "libmojoshader.dll" })
                if (Has(dir, f)) ev.Add($"{f} present");
            return (fam, cls, xna[0].Path);
        }

        // Unity: UnityPlayer.dll (Mono) or GameAssembly.dll + baselib.dll (IL2CPP), data folder with boot.config/globalgamemanagers
        var unityData = Directory.EnumerateDirectories(dir).Where(d => Has(d, "globalgamemanagers") || Has(d, "data.unity3d") || Has(d, "boot.config")).ToList();
        bool unityPlayer = Has(dir, "UnityPlayer.dll"), il2cpp = Has(dir, "GameAssembly.dll");
        if (unityPlayer || il2cpp && Has(dir, "baselib.dll") || unityData.Count > 0)
        {
            if (unityPlayer) ev.Add("UnityPlayer.dll");
            if (il2cpp) ev.Add($"GameAssembly.dll ({new FileInfo(Path.Combine(dir, "GameAssembly.dll")).Length / 1048576} MB, IL2CPP native code)" + (Has(dir, "baselib.dll") ? ", baselib.dll" : ""));
            foreach (var d in unityData)
                ev.Add($"{Path.GetFileName(d)}\\: " + string.Join(", ", new[] { "globalgamemanagers", "data.unity3d", "boot.config" }.Where(f => Has(d, f))));
            var managedDir = unityData.Select(d => Path.Combine(d, "Managed")).FirstOrDefault(Directory.Exists);
            string backend = il2cpp ? "IL2CPP: the C# is compiled to C++ ahead of time" : managedDir != null ? "Mono scripting backend" : "scripting backend not identified";
            if (managedDir != null && Has(managedDir, "Assembly-CSharp.dll"))
                ev.Add($"Managed\\Assembly-CSharp.dll {new FileInfo(Path.Combine(managedDir, "Assembly-CSharp.dll")).Length / 1024} KB (game scripts against UnityEngine)");
            return ("other", $"Unity ({backend})", null);
        }

        // Unreal: Engine\ next to <Project>\Binaries\Win64 or <Project>\Content\Paks
        var engine = FindChildDir(dir, "Engine");
        var ueProject = Directory.EnumerateDirectories(dir).FirstOrDefault(d => FindChildDir(d, "Binaries", "Win64") != null || FindChildDir(d, "Content", "Paks") != null);
        if (engine != null && ueProject != null)
        {
            ev.Add($"Engine\\ and {Path.GetFileName(ueProject)}\\Binaries or \\Content\\Paks");
            return ("other", "Unreal Engine (native C++)", null);
        }

        // Source / Source 2 (Valve)
        var s2 = FindChildDir(dir, "game", "bin", "win64");
        if (s2 != null)
        {
            ev.Add("game\\bin\\win64\\" + (Directory.EnumerateFiles(s2, "*.exe").Select(Path.GetFileName).FirstOrDefault() ?? ""));
            return ("other", "Source 2 (Valve, native C++)", null);
        }
        var gameinfo = Directory.EnumerateDirectories(dir).FirstOrDefault(d => Has(d, "gameinfo.txt"));
        if (Has(dir, "hl2.exe") || gameinfo != null)
        {
            if (gameinfo != null) ev.Add($"{Path.GetFileName(gameinfo)}\\gameinfo.txt");
            if (Has(dir, "hl2.exe")) ev.Add("hl2.exe");
            if (exes.Count == 0) ev.Add("no executable at the top level (content folders only)");
            return ("other", "Source (Valve, native C++)", null);
        }
        if (Has(dir, "data.win")) { ev.Add("data.win"); return ("other", "GameMaker", null); }

        if (exes.Count > 0)
        {
            var managed = probes.Where(p => p.Managed).ToList();
            if (managed.Count > 0)
            {
                ev.Add(string.Join(", ", managed.Select(p => Path.GetFileName(p.Path))) + ": managed, no XNA-family reference");
                return ("other", "managed program (no XNA-family reference)", null);
            }
            foreach (var p in probes.Take(3)) ev.Add($"{Path.GetFileName(p.Path)}: native {p.Machine} PE, no CLI header");
            var hints = Sniff(probes.Select(p => p.Path).OrderByDescending(f => new FileInfo(f).Length).First());
            if (hints.Count > 0) ev.Add("strings: " + string.Join(", ", hints));
            foreach (var f in dlls.Select(Path.GetFileName).Take(6)) ev.Add(f);
            return ("other", "native executable (no CLI header; engine not identified by marker files)", null);
        }
        if (!Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Any())
        {
            ev.Add("no executable files: " + string.Join(", ", Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).Take(6)));
            return ("not-installed", "not installed (no executable files in the folder)", null);
        }
        return ("other", "not identified (executables only below the top level)", null);
    }

    static readonly string[] Markers = { "cocos2d", "SDL_CreateWindow", "Godot Engine", "Marmalade", "UnrealEngine", "GameMaker", "NinjaKiwi", "Ninja Kiwi", "LÖVE", "luajit", "Ogre", "irrlicht" };

    /// <summary>Engine name strings found in the first 64 MB of a native executable.</summary>
    static List<string> Sniff(string path)
    {
        var found = new List<string>();
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[Math.Min(fs.Length, 64L << 20)];
            fs.ReadExactly(b, 0, b.Length);
            foreach (var m in Markers)
                if (b.AsSpan().IndexOf(Encoding.UTF8.GetBytes(m)) >= 0) found.Add(m);
        }
        catch (IOException) { }
        return found;
    }
}

/// <summary>The program's assemblies: the entry plus the managed DLLs next to it that it needs.</summary>
public static class Closure
{
    static readonly string[] KnownThirdParty =
    {
        "Steamworks.NET", "Facepunch.Steamworks", "SharpDX", "Newtonsoft.Json", "NVorbis", "Lidgren.Network", "OpenTK", "SDL2-CS", "SDL2#",
        "Tao.", "Ionic.Zip", "DotNetZip", "ICSharpCode.SharpZipLib", "protobuf-net", "GalaxyCSharp", "DiscordRPC", "Discord", "NAudio",
        "NLog", "log4net", "Mono.Cecil", "MonoGame.Extended", "Nez", "FmodNET", "FMOD", "NVorbis", "ZipStorer", "LitJson", "YamlDotNet",
        "Gwen", "Squid", "TiledSharp", "FarseerPhysics", "Box2D", "BEPUphysics", "Jitter", "Spine", "SharpFont", "Xceed", "ProtoBuf",
    };

    public static bool IsKnownThirdParty(string name) =>
        KnownThirdParty.Any(k => name.StartsWith(k, StringComparison.OrdinalIgnoreCase));

    public sealed class Result
    {
        public List<string> Game = new(), ThirdParty = new(), Framework = new(), Bcl = new(), Missing = new();
    }

    /// <summary>
    /// Walks the entry's assembly references through the DLLs next to it (and in
    /// <paramref name="extraDirs"/>): BCL and XNA-framework names stop the walk (they are
    /// replaced), known or strong-named libraries are third-party, the rest is game code.
    /// </summary>
    public static Result Of(string entry, IEnumerable<string> extraDirs = null)
    {
        var r = new Result();
        string dir = Path.GetDirectoryName(Path.GetFullPath(entry));
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in new[] { dir }.Concat(extraDirs ?? Array.Empty<string>()))
            foreach (var f in Directory.EnumerateFiles(d))
                if (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    files.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var q = new Queue<string>();
        void Add(string p) { if (seen.Add(Path.GetFullPath(p))) { r.Game.Add(p); q.Enqueue(p); } }
        Add(entry);
        while (q.Count > 0)
        {
            var p = PeProbe.Read(q.Dequeue());
            foreach (var (name, _) in p.Refs)
            {
                if (Areas.IsBclAssembly(name))
                {
                    if (files.TryGetValue(name, out var bf) && !r.Bcl.Contains(bf)) r.Bcl.Add(bf);
                    continue;
                }
                if (Areas.IsXnaFrameworkAssembly(name))
                {
                    if (files.TryGetValue(name, out var ff) && !r.Framework.Contains(ff)) r.Framework.Add(ff);
                    continue;
                }
                if (!files.TryGetValue(name, out var f)) { if (!r.Missing.Contains(name)) r.Missing.Add(name); continue; }
                var fp = PeProbe.Read(f);
                if (!fp.Managed) continue;
                if (IsKnownThirdParty(name) || fp.HasPublicKey) { if (!r.ThirdParty.Contains(f)) r.ThirdParty.Add(f); continue; }
                Add(f);
            }
        }
        return r;
    }
}
