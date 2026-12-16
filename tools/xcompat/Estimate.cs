namespace XCompat;

/// <summary>The work left, as counts derived from the measurements. Labelled as an estimate.</summary>
public static class Estimates
{
    public static Estimate Build(Report rep, List<RefUse> uses)
    {
        var e = new Estimate();
        var miss = rep.Missing.Where(m => !m.Blocked).ToList();   // blocked members bind once the blocking type exists
        var xm = miss.Where(m => m.Group == Areas.Xna && m.Kind != "type").ToList();
        var bm = miss.Where(m => m.Group == Areas.Bcl && m.Kind != "type").ToList();
        var tm = miss.Where(m => m.Group == Areas.Third && m.Kind != "type").ToList();
        e.MissingXnaTypes = miss.Count(m => m.Group == Areas.Xna && m.Kind == "type");
        e.MissingBclTypes = miss.Count(m => m.Group == Areas.Bcl && m.Kind == "type");
        e.MissingXnaMembers = xm.Count; e.MissingXnaSites = xm.Sum(m => m.Sites);
        e.MissingBclMembers = bm.Count; e.MissingBclSites = bm.Sum(m => m.Sites);
        e.MissingThirdPartyMembers = tm.Count; e.MissingThirdPartySites = tm.Sum(m => m.Sites);
        e.MissingXnaByArea = xm.GroupBy(m => m.Area).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());
        e.MissingBclByArea = bm.GroupBy(m => m.Area).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());
        e.ThirdPartyByAssembly = tm.GroupBy(m => m.Area).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());

        bool Is3D(RefUse u) => u.Group == Areas.Xna && !u.IsType && (Areas.ThreeDTypes.Contains(Areas.ShortName(u.Owner))
            || (Areas.ShortName(u.Owner) == "GraphicsDevice" && Areas.ThreeDDeviceMembers.Contains(u.Member)));
        var td = uses.Where(Is3D).GroupBy(u => u.Name).Select(g => (Ok: g.All(u => u.Ok), Sites: g.Sum(u => u.Sites))).ToList();
        e.ThreeDMembers = td.Count; e.ThreeDMembersMissing = td.Count(x => !x.Ok);
        e.ThreeDSites = td.Sum(x => x.Sites); e.ThreeDSitesBound = td.Where(x => x.Ok).Sum(x => x.Sites);
        e.EffectSites = uses.Where(u => u.Group == Areas.Xna && !u.IsType && Areas.EffectTypes.Contains(Areas.ShortName(u.Owner))).Sum(u => u.Sites);

        e.PInvokeMethodsGame = rep.PInvoke.Where(p => p.Role == "game").Sum(p => p.Methods);
        e.PInvokeMethodsThirdParty = rep.PInvoke.Where(p => p.Role != "game").Sum(p => p.Methods);
        e.NativeDlls = rep.PInvoke.Select(p => p.Dll).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var uf = rep.Features.Where(f => f.Status == "unsupported" && f.Count > 0).ToList();
        e.UnsupportedFeatureSites = uf.Sum(f => f.Count);
        e.UnsupportedFeatures = uf.Select(f => $"{f.Name}: {f.Count}").ToList();
        if (rep.Methods != null && rep.Methods.Compiled + rep.Methods.Failed > 0)
            e.MethodsCompilingPct = 100.0 * rep.Methods.Compiled / (rep.Methods.Compiled + rep.Methods.Failed);

        string Areas_(Dictionary<string, int> d) => d.Count == 0 ? "" : " (" + string.Join(", ", d.Select(kv => $"{kv.Key} {kv.Value}")) + ")";
        e.Lines.Add($"XNA layer: {e.MissingXnaTypes} types and {e.MissingXnaMembers} members to add{Areas_(e.MissingXnaByArea)}, used at {e.MissingXnaSites:N0} IL sites.");
        e.Lines.Add($"Corlib: {e.MissingBclTypes} types and {e.MissingBclMembers} members to add{Areas_(e.MissingBclByArea)}, used at {e.MissingBclSites:N0} IL sites.");
        if (e.MissingThirdPartyMembers > 0)
            e.Lines.Add($"Third-party libraries: {e.MissingThirdPartyMembers} members{Areas_(e.ThirdPartyByAssembly)} at {e.MissingThirdPartySites:N0} IL sites, to replace with stubs or to compile with the game.");
        e.Lines.Add($"3D: {e.ThreeDSites:N0} IL sites use 3D-pipeline XNA API ({e.ThreeDMembers} members, {e.ThreeDMembersMissing} of them missing); {e.EffectSites:N0} sites use Effect objects (each effect needs a translated shader).");
        e.Lines.Add($"Native code: {e.PInvokeMethodsGame} P/Invoke methods in the game, {e.PInvokeMethodsThirdParty} in its third-party libraries" +
                    (e.NativeDlls.Count > 0 ? $" (DLLs: {string.Join(", ", e.NativeDlls)})" : "") + ".");
        e.Lines.Add($"Compiler: {e.UnsupportedFeatureSites:N0} uses of CIL features cil2c does not support" +
                    (e.UnsupportedFeatures.Count > 0 ? $" ({string.Join("; ", e.UnsupportedFeatures)})" : "") + ".");
        if (rep.Methods != null)
            e.Lines.Add($"Today {e.MethodsCompilingPct:F1}% of the game's non-generic method bodies ({rep.Methods.Compiled:N0} of {rep.Methods.Compiled + rep.Methods.Failed:N0}) compile to C on their own.");
        return e;
    }
}
