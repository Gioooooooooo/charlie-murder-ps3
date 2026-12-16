using System.Text;

namespace XCompat;

/// <summary>Markdown: one report, the proof table over many reports, the library scan.</summary>
public static class Render
{
    public static string Pct(long a, long b) => b == 0 ? "-" : (100.0 * a / b).ToString(a == b ? "F0" : "F1") + "%";
    static string Esc(string s) => (s ?? "").Replace("|", "\\|");

    public static AreaCoverage Group(Report r, string g) => r.Coverage.FirstOrDefault(c => c.Group == g && c.Area == "(all)");

    public static string Report(Report r, int topMissing = 60)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# xcompat: {r.Label}");
        sb.AppendLine();
        sb.AppendLine($"| | |");
        sb.AppendLine($"| --- | --- |");
        sb.AppendLine($"| Classification | {Esc(r.Classification)} |");
        sb.AppendLine($"| Family | `{r.Family}` |");
        sb.AppendLine($"| Input kind | {r.InputKind} |");
        sb.AppendLine($"| Layers | {Esc(r.Layers)}{(r.LayersCommit.Length > 0 ? $" at `{r.LayersCommit}`" : "")} |");
        sb.AppendLine($"| Date | {r.Date} |");
        sb.AppendLine();
        if (r.Evidence.Count > 0)
        {
            sb.AppendLine("Evidence:");
            sb.AppendLine();
            foreach (var e in r.Evidence) sb.AppendLine($"- {e}");
            sb.AppendLine();
        }
        if (r.Stfs != null) sb.AppendLine($"STFS package: magic `{r.Stfs.Magic}`, content type {r.Stfs.ContentType}, title ID {r.Stfs.TitleId}, \"{r.Stfs.DisplayName}\".\n");
        if (r.Xex.Count > 0)
        {
            sb.AppendLine("| XEX | Size | Original PE name | Flags | Title ID | Encryption / compression | Imports (header records) |");
            sb.AppendLine("| --- | ---: | --- | --- | --- | --- | --- |");
            foreach (var x in r.Xex)
                sb.AppendLine($"| `{x.File}` | {x.Size:N0} | {x.PeName} | {x.ModuleFlags} | {x.TitleId} | {x.Encryption} / {x.Compression} | {string.Join(", ", x.Imports.Select(i => $"{i.Library} {i.Version} ({i.Records})"))}{(x.Error != null ? " " + x.Error : "")} |");
            sb.AppendLine();
        }
        if (r.Assemblies.Count > 0)
        {
            sb.AppendLine("## Assemblies");
            sb.AppendLine();
            sb.AppendLine("| File | Role | Size | Managed | Types | Methods (with IL) | IL bytes | P/Invoke methods | calli |");
            sb.AppendLine("| --- | --- | ---: | --- | ---: | ---: | ---: | --- | ---: |");
            foreach (var a in r.Assemblies)
                sb.AppendLine($"| `{a.File}` | {a.Role} | {a.Size:N0} | {(a.Managed ? (a.ILOnly ? "IL only" : "mixed-mode") : "native")} | {(a.Managed ? a.Types.ToString("N0") : "")} | {(a.Managed ? $"{a.Methods:N0} ({a.MethodsWithBody:N0})" : "")} | {(a.Managed ? a.ILBytes.ToString("N0") : "")} | {(a.PInvokeDlls.Count > 0 ? string.Join(", ", a.PInvokeDlls.Select(kv => $"{kv.Key} {kv.Value}")) : "")} | {(a.Calli > 0 ? a.Calli.ToString("N0") : "")} |");
            sb.AppendLine();
        }
        if (r.GameCode != null)
            sb.AppendLine($"Game code: {r.GameCode.Assemblies} assemblies, {r.GameCode.Types:N0} types, {r.GameCode.Methods:N0} methods ({r.GameCode.MethodsWithBody:N0} with IL), {r.GameCode.ILBytes:N0} IL bytes, {r.GameCode.Instructions:N0} instructions.\n");
        if (r.Coverage.Count > 0)
        {
            sb.AppendLine("## Binding coverage");
            sb.AppendLine();
            sb.AppendLine("References of the game's assemblies to other assemblies, bound by name the way cil2c binds them against the");
            sb.AppendLine("replacement corlib and XNA layer. *Members* are distinct referenced members; *IL sites* weight them by use.");
            sb.AppendLine($"*Blocked*: present in the layer, but the signature names a missing type of another group. {r.IgnoredAttributeRefs} custom-attribute-only references are not counted (cil2c ignores custom attributes).");
            sb.AppendLine();
            sb.AppendLine("| Group | Area | Types bound | Members bound | blocked | IL sites bound | |");
            sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: |");
            foreach (var c in r.Coverage)
            {
                bool all = c.Area == "(all)";
                string b(string s) => all ? $"**{s}**" : s;
                sb.AppendLine($"| {b(c.Group)} | {b(c.Area)} | {b($"{c.TypesBound} / {c.Types}")} | {b($"{c.MembersBound} / {c.Members}")} | {c.MembersBlocked} | {b($"{c.SitesBound:N0} / {c.Sites:N0}")} | {b(Pct(c.SitesBound, c.Sites))} |");
            }
            sb.AppendLine();
        }
        if (r.Missing.Count > 0)
        {
            sb.AppendLine($"## Missing, by IL use (top {Math.Min(topMissing, r.Missing.Count)} of {r.Missing.Count})");
            sb.AppendLine();
            sb.AppendLine("| Group | Area | Kind | Reference | IL sites | Why |");
            sb.AppendLine("| --- | --- | --- | --- | ---: | --- |");
            foreach (var m in r.Missing.Take(topMissing))
                sb.AppendLine($"| {m.Group} | {m.Area} | {m.Kind} | `{Esc(m.Name)}` | {m.Sites:N0} | {Esc(m.Reason)} |");
            sb.AppendLine();
        }
        if (r.Features.Count > 0)
        {
            sb.AppendLine("## Hard CIL features");
            sb.AppendLine();
            sb.AppendLine("| Area | Feature | Count | cil2c today | Note | Detail |");
            sb.AppendLine("| --- | --- | ---: | --- | --- | --- |");
            foreach (var f in r.Features)
                sb.AppendLine($"| {f.Area} | {Esc(f.Name)} | {f.Count:N0} | {f.Status} | {Esc(f.Note)} | {Esc(f.Detail)} |");
            sb.AppendLine();
        }
        if (r.PInvoke.Count > 0)
        {
            sb.AppendLine("## P/Invoke (native DLLs)");
            sb.AppendLine();
            sb.AppendLine("| Assembly | Role | DLL | Methods |");
            sb.AppendLine("| --- | --- | --- | ---: |");
            foreach (var p in r.PInvoke) sb.AppendLine($"| `{p.Module}` | {p.Role} | `{p.Dll}` | {p.Methods} |");
            sb.AppendLine();
        }
        if (r.Methods != null)
        {
            var m = r.Methods;
            sb.AppendLine("## Method bodies compiled to C in isolation");
            sb.AppendLine();
            sb.AppendLine($"**{m.Compiled:N0} of {m.Compiled + m.Failed:N0} compile** ({Pct(m.Compiled, m.Compiled + m.Failed)}; {m.CompiledIL:N0} of {m.CompiledIL + m.FailedIL:N0} body bytes); {m.Skipped:N0} bodies in generic types or methods not checked.");
            sb.AppendLine();
            if (m.Buckets.Count > 0)
            {
                sb.AppendLine("| First error in the method | Methods | Body bytes |");
                sb.AppendLine("| --- | ---: | ---: |");
                foreach (var bk in m.Buckets) sb.AppendLine($"| {Esc(bk.Reason)} | {bk.Methods:N0} | {bk.ILBytes:N0} |");
                sb.AppendLine();
            }
        }
        if (r.Content != null && r.Content.Files > 0)
        {
            sb.AppendLine($"Files in the folder: {r.Content.Files:N0} ({r.Content.Bytes / 1048576.0:F1} MB); by extension: " +
                          string.Join(", ", r.Content.ByExtension.Select(kv => $"{kv.Key} {kv.Value:N0}")) + ".\n");
        }
        if (r.Estimate != null)
        {
            sb.AppendLine("## Work left");
            sb.AppendLine();
            sb.AppendLine($"**{r.Estimate.Label}**");
            sb.AppendLine();
            foreach (var l in r.Estimate.Lines) sb.AppendLine($"- {l}");
            sb.AppendLine();
        }
        if (r.Notes.Count > 0)
        {
            sb.AppendLine("Notes:");
            sb.AppendLine();
            foreach (var n in r.Notes) sb.AppendLine($"- {n}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>The proof table: one row per report.</summary>
    public static string Table(List<Report> reps)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Game | Classification | Managed code (IL bytes, methods) | BCL members bound | BCL IL sites bound | XNA members bound | XNA IL sites bound | Missing XNA members by area | Missing BCL members | Unsupported CIL feature uses | P/Invoke methods | Methods compiling to C |");
        sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | --- | ---: | --- | ---: | ---: |");
        foreach (var r in reps)
        {
            var b = Group(r, Areas.Bcl); var x = Group(r, Areas.Xna);
            string code = r.GameCode != null ? $"{r.GameCode.ILBytes:N0} B, {r.GameCode.MethodsWithBody:N0}" : "-";
            string mem(AreaCoverage c) => c == null ? "-" : $"{c.MembersBound} / {c.Members} ({Pct(c.MembersBound, c.Members)})";
            string site(AreaCoverage c) => c == null ? "-" : $"{c.SitesBound:N0} / {c.Sites:N0} ({Pct(c.SitesBound, c.Sites)})";
            var e = r.Estimate;
            string xa = e == null ? "-" : e.MissingXnaMembers == 0 ? "0" : $"{e.MissingXnaMembers}: " + string.Join(", ", e.MissingXnaByArea.Select(kv => $"{kv.Key} {kv.Value}"));
            string bm = e == null ? "-" : e.MissingBclMembers.ToString();
            string uf = e == null ? "-" : e.UnsupportedFeatures.Count == 0 ? "0" : string.Join("; ", e.UnsupportedFeatures);
            string pin = e == null ? "-" : $"{e.PInvokeMethodsGame}" + (e.PInvokeMethodsThirdParty > 0 ? $" (+{e.PInvokeMethodsThirdParty} in third-party)" : "");
            string meth = r.Methods == null ? "-" : $"{r.Methods.Compiled:N0} / {r.Methods.Compiled + r.Methods.Failed:N0} ({Pct(r.Methods.Compiled, r.Methods.Compiled + r.Methods.Failed)})";
            sb.AppendLine($"| {Esc(r.Label)} | {Esc(r.Classification)} | {code} | {mem(b)} | {site(b)} | {mem(x)} | {site(x)} | {Esc(xa)} | {bm} | {Esc(uf)} | {pin} | {meth} |");
        }
        return sb.ToString();
    }

    public sealed class ScanRow
    {
        public string Root = "", Folder = "", Family = "", Classification = "", Report = "";
        public List<string> Evidence = new();
    }

    public static string Scan(List<ScanRow> rows, List<string> notes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Folder | Family | Classification | Evidence |");
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var r in rows)
            sb.AppendLine($"| {Esc(r.Folder)} | `{r.Family}` | {Esc(r.Classification)} | {Esc(string.Join("; ", r.Evidence))} |");
        sb.AppendLine();
        foreach (var n in notes) sb.AppendLine($"- {n}");
        return sb.ToString();
    }
}
