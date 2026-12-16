namespace XCompat;

public sealed class Options
{
    public string Libs, Out = ".", Work, Name, Managed, XexUnpack, Image, LayersCommit = "", Repo, Md;
    public List<string> Inputs = new();
    public Options With(string name) { var o = (Options)MemberwiseClone(); o.Name = name; o.Inputs = new(); return o; }
}

/// <summary>Classifies one input and, for managed games, measures it.</summary>
public static class Analyzer
{
    public static string Slug(string s)
    {
        var chars = s.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var t = new string(chars);
        while (t.Contains("--")) t = t.Replace("--", "-");
        return t.Trim('-');
    }

    public static Report Run(string input, Options o)
    {
        input = Path.GetFullPath(input);
        var rep = new Report
        {
            Input = input,
            Label = o.Name ?? Path.GetFileNameWithoutExtension(input.TrimEnd('\\', '/')),
            Date = DateTime.Now.ToString("yyyy-MM-dd"),
            LayersCommit = o.LayersCommit ?? "",
        };
        string work = Path.Combine(o.Work ?? Path.Combine(o.Out, "work"), Slug(rep.Label));
        if (Directory.Exists(input)) Folder(rep, input, o, work);
        else if (File.Exists(input)) FileInput(rep, input, o, work);
        else throw new ArgumentException("no such file or folder: " + input);
        return rep;
    }

    static void FileInput(Report rep, string path, Options o, string work)
    {
        string magic = Bin.Magic(path);
        if (magic == "XEX2")
        {
            rep.InputKind = "xex";
            Xex360(rep, Path.GetDirectoryName(path), new List<string> { path }, o, work);
            return;
        }
        if (Stfs.IsStfs(magic))
        {
            rep.InputKind = "stfs";
            rep.Stfs = Stfs.Read(path);
            string outDir = Path.Combine(work, "pkg");
            rep.Stfs.ExtractedTo = outDir;
            rep.Evidence.Add($"STFS {rep.Stfs.Magic} package, content type {rep.Stfs.ContentType}, title ID {rep.Stfs.TitleId}");
            if (!Stfs.Extract(path, outDir, Repo(o), rep.Notes)) { rep.Family = "other"; rep.Classification = "STFS package (extraction failed)"; return; }
            Folder(rep, outDir, o, work);
            return;
        }
        var p = PeProbe.Read(path);
        if (!p.IsPe) { rep.InputKind = "file"; rep.Family = "other"; rep.Classification = "not a PE, XEX or STFS file"; return; }
        rep.InputKind = "assembly";
        if (!p.Managed) { rep.Family = "other"; rep.Classification = $"native {p.Machine} PE (no CLI header)"; return; }
        var (fam, cls, _) = Engines.ManagedFamily(p, Path.GetDirectoryName(path));
        rep.Family = fam; rep.Classification = cls;
        rep.Evidence.Add($"{Path.GetFileName(path)}: managed ({(p.ILOnly ? "IL only" : "mixed-mode")}), assembly references: " +
                         string.Join(", ", p.Refs.Select(r => $"{r.Name} {r.Version}")));
        Managed(rep, path, o, null, null);
    }

    static void Folder(Report rep, string dir, Options o, string work)
    {
        if (rep.InputKind.Length == 0) rep.InputKind = "folder";
        var xex = Directory.EnumerateFiles(dir, "*.xex").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (xex.Count > 0) { Xex360(rep, dir, xex, o, work); return; }
        var (fam, cls, entry) = Engines.Classify(dir, rep.Evidence);
        rep.Family = fam; rep.Classification = cls;
        if (entry != null) Managed(rep, entry, o, null, dir);
    }

    static string RuntimeDir(string dir)
    {
        var rt = Directory.EnumerateDirectories(dir).FirstOrDefault(d => Path.GetFileName(d).Equals("Runtime", StringComparison.OrdinalIgnoreCase));
        return rt == null ? null : Directory.EnumerateDirectories(rt).FirstOrDefault(d => Directory.EnumerateFiles(d).Any(f =>
        {
            string n = Path.GetFileName(f);
            return n.StartsWith("MXF", StringComparison.OrdinalIgnoreCase) || n.Equals("NetCFUserMode.dll", StringComparison.OrdinalIgnoreCase)
                || n.Equals("RuntimeHost.xex", StringComparison.OrdinalIgnoreCase);
        }));
    }

    /// <summary>An extracted Xbox 360 package (or one XEX in it): XNA stub or native.</summary>
    static void Xex360(Report rep, string dir, List<string> xexFiles, Options o, string work)
    {
        var infos = xexFiles.Select(Xex.Parse).ToList();
        rep.Xex.AddRange(infos);
        string runtime = RuntimeDir(dir);
        int stub = infos.FindIndex(x => x.IsXnaStub);
        if (runtime != null)
        {
            var files = Directory.EnumerateFiles(runtime).Select(Path.GetFileName).ToList();
            rep.Evidence.Add($"Runtime\\{Path.GetFileName(runtime)}\\: the .NET Compact Framework and XNA runtime the package carries ({files.Count} files: " +
                             $"{files.Count(f => f.StartsWith("MXF", StringComparison.OrdinalIgnoreCase))} MXF*.dll.xex XNA assemblies, " +
                             string.Join(", ", files.Where(f => f is "NetCFUserMode.dll" or "RuntimeHost.xex" or "mscorlib.dll.xex")) + ")");
        }
        if (stub >= 0)
            rep.Evidence.Add($"{infos[stub].File}: XEX2 whose original PE name is StubBin.dll (the XNA stub that carries the CLI assembly), " +
                             $"title ID {infos[stub].TitleId}, {infos[stub].Encryption} / {infos[stub].Compression}");
        if (runtime == null && stub < 0) { Native360(rep, xexFiles, infos, o); return; }

        rep.Family = "xna-360";
        rep.Classification = $"XNA game for Xbox 360 (managed CIL in an XNA stub XEX; runtime {(runtime != null ? Path.GetFileName(runtime) : "?")})";
        string stubXex = stub >= 0 ? xexFiles[stub] : xexFiles.FirstOrDefault(f => Path.GetFileName(f).Equals("game.exe.xex", StringComparison.OrdinalIgnoreCase));
        string managed = o.Managed;
        if (managed == null)
        {
            string img = o.Image;
            if (img == null && o.XexUnpack != null && stubXex != null) img = Xex.Unpack(stubXex, o.XexUnpack, work, rep.Notes);
            if (img != null)
            {
                var bytes = File.ReadAllBytes(img);
                var (off, len) = Xex.FindEmbeddedAssembly(bytes);
                if (off < 0) rep.Notes.Add($"no embedded CLI assembly found in {Path.GetFileName(img)}");
                else
                {
                    managed = Path.Combine(work, "managed", "game.exe");
                    Directory.CreateDirectory(Path.GetDirectoryName(managed));
                    File.WriteAllBytes(managed, bytes.AsSpan(off, len).ToArray());
                    rep.Evidence.Add($"CLI assembly carved from the unpacked stub image at offset 0x{off:X} ({len:N0} bytes, like tools/extract_package.py)");
                }
            }
        }
        if (managed == null)
        {
            rep.Notes.Add("The CLI assembly is inside the encrypted stub XEX: pass --xexunpack <tool> (a XEX2 unpacker with `--raw-image OUT IN`) or --managed <carved assembly> to measure it.");
            return;
        }
        var probe = PeProbe.Read(managed);
        var (_, cls, _) = Engines.ManagedFamily(probe, dir);
        rep.Classification = cls;
        Managed(rep, managed, o, dir, dir);
    }

    static void Native360(Report rep, List<string> xexFiles, List<XexInfo> infos, Options o)
    {
        rep.Family = "native-360";
        rep.Classification = "native Xbox 360 executable (PowerPC code, no CLI payload)";
        var main = infos.FirstOrDefault(x => x.File.Equals("default.xex", StringComparison.OrdinalIgnoreCase)) ?? infos[0];
        rep.Evidence.Add($"{main.File}: original PE name {main.PeName}, module flags {main.ModuleFlags}, title ID {main.TitleId}, " +
                         $"imports {string.Join(", ", main.Imports.Select(i => $"{i.Library} {i.Version} ({i.Records} records)"))}");
        rep.Evidence.Add("no Runtime\\ folder with the .NET Compact Framework and no XNA stub XEX (original PE name StubBin.dll)");
        if (o.Image != null)
        {
            var bytes = File.ReadAllBytes(o.Image);
            var (off, _) = Xex.FindEmbeddedAssembly(bytes);
            int roots = Xex.CountMetadataRoots(bytes);
            rep.Evidence.Add($"unpacked image {Path.GetFileName(o.Image)} ({bytes.Length:N0} bytes): " +
                             (off < 0 ? "no embedded PE with a CLI header" : $"an embedded CLI PE at 0x{off:X}") + $", {roots} CLI metadata signatures (BSJB)");
        }
    }

    static string Repo(Options o)
    {
        if (o.Repo != null) return o.Repo;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tools", "stfs_extract.py"))) return d.FullName;
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tools", "stfs_extract.py"))) return d.FullName;
        return ".";
    }

    /// <summary>Measures a managed game: assemblies, binding coverage, features, estimate.</summary>
    static void Managed(Report rep, string entry, Options o, string searchDir, string folder)
    {
        if (o.Libs == null) throw new ArgumentException("--libs <folder with Cil2C.Corlib.dll and Cil2C.Xna.dll> is needed to measure managed code");
        string corlib = Path.Combine(o.Libs, "Cil2C.Corlib.dll"), xna = Path.Combine(o.Libs, "Cil2C.Xna.dll");
        if (!File.Exists(corlib) || !File.Exists(xna)) throw new ArgumentException($"{o.Libs} must contain Cil2C.Corlib.dll and Cil2C.Xna.dll (dotnet build xna/Xna/Cil2C.Xna.csproj)");
        rep.Layers = "Cil2C.Corlib.dll (bcl/corlib) + Cil2C.Xna.dll (xna/Xna)";

        var cl = Closure.Of(entry, searchDir != null ? new[] { searchDir } : null);
        var game = cl.Game.Select(p => Features.Probe(p, "game")).ToList();
        rep.Assemblies.AddRange(game);
        rep.Assemblies.AddRange(cl.ThirdParty.Select(p => Features.Probe(p, "third-party")));
        rep.Assemblies.AddRange(cl.Framework.Select(p => Features.Probe(p, "XNA framework (replaced by xna/Xna)")));
        rep.Assemblies.AddRange(cl.Bcl.Select(p => Features.Probe(p, "BCL copy (replaced by the corlib)")));
        if (folder != null)
            foreach (var f in Directory.EnumerateFiles(folder, "*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (rep.Assemblies.Any(a => a.File.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase))) continue;
                var pp = PeProbe.Read(f);
                if (!pp.IsPe) continue;
                rep.Assemblies.Add(pp.Managed ? Features.Probe(f, "managed, not referenced by the game")
                    : new AsmInfo { File = Path.GetFileName(f), Role = "native DLL", Size = new FileInfo(f).Length });
            }
        foreach (var m in cl.Missing) rep.Notes.Add($"referenced assembly not found next to the game: {m}");

        rep.GameCode = new CodeSize
        {
            Assemblies = game.Count, Types = game.Sum(a => a.Types), Methods = game.Sum(a => a.Methods),
            MethodsWithBody = game.Sum(a => a.MethodsWithBody), ILBytes = game.Sum(a => a.ILBytes), Instructions = game.Sum(a => a.Instructions),
        };
        foreach (var a in rep.Assemblies.Where(a => a.Role is "game" or "third-party"))
            foreach (var kv in a.PInvokeDlls.OrderByDescending(kv => kv.Value))
                rep.PInvoke.Add(new PInvokeRow { Module = a.File, Role = a.Role, Dll = kv.Key, Methods = kv.Value });

        var uses = Coverage.Run(rep, cl.Game, xna, corlib);
        Features.Run(rep, game, cl.Game, uses);
        if (folder != null) rep.Content = Content(folder);
        rep.Estimate = Estimates.Build(rep, uses);
    }

    static ContentStats Content(string dir)
    {
        var s = new ContentStats();
        var by = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            s.Files++;
            try { s.Bytes += new FileInfo(f).Length; } catch (IOException) { }
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext.Length == 0) ext = "(none)";
            by[ext] = by.GetValueOrDefault(ext) + 1;
        }
        s.ByExtension = by.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(14).ToDictionary(kv => kv.Key, kv => kv.Value);
        return s;
    }
}
