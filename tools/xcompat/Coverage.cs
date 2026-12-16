using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using Cil2C;

namespace XCompat;

/// <summary>One external reference (TypeRef or MemberRef row) of a game module.</summary>
public sealed class RefUse
{
    public string Group, Area, Kind, Owner, Member, Name, Why, BlockedBy;
    public bool Ok, Blocked, AttrOnly;
    public long Sites;
    public bool IsType => Kind == "type";
}

/// <summary>
/// Binds every TypeRef and MemberRef of the game's assemblies to the replacement corlib + XNA
/// layer with cil2c's own TypeSystem (by namespace + name + signature, as the real build does,
/// see compiler/Cil2C/LinkReport.cs), then compiles every non-generic method body to C in
/// isolation. References between the game's own assemblies are not counted.
/// </summary>
public static class Coverage
{
    static readonly Regex Unresolved = new(@"unresolved type (\S+) \(referenced by .*? from \[([^\]]*)\]\)", RegexOptions.Compiled);

    public static List<RefUse> Run(Report rep, List<string> game, string xnaDll, string corlibDll)
    {
        var ts = new TypeSystem(game.Concat(new[] { xnaDll, corlibDll }).ToList());
        var mods = ts.Modules.Take(game.Count).ToList();
        var internalAsm = new HashSet<string>(mods.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        var programTypes = mods.SelectMany(m => m.MD.TypeDefinitions.Select(h => ts.GetDef(m, h).FullName))
            .Where(n => n.Length > 2 && n != "<Module>").Distinct().OrderByDescending(n => n.Length).ToList();
        string Mask(string s)
        {
            if (s == null) return null;
            foreach (var n in programTypes) if (s.Contains(n, StringComparison.Ordinal)) s = s.Replace(n, "<program type>");
            foreach (var n in internalAsm) s = s.Replace("referenced by " + n + " ", "referenced by <program> ");
            return s;
        }

        var uses = new List<RefUse>();
        foreach (var m in mods) Collect(ts, m, internalAsm, uses);
        foreach (var u in uses) u.Why = Mask(u.Why);

        // custom-attribute-only references: cil2c never binds custom attributes
        var attrOwners = uses.Where(u => !u.IsType).GroupBy(u => u.Owner).Where(g => g.All(u => u.AttrOnly)).Select(g => g.Key).ToHashSet();
        foreach (var u in uses.Where(u => u.IsType && attrOwners.Contains(u.Name) && u.Name.EndsWith("Attribute", StringComparison.Ordinal)))
            u.AttrOnly = true;
        rep.IgnoredAttributeRefs = uses.Count(u => u.AttrOnly);
        var live = uses.Where(u => !u.AttrOnly).ToList();

        // distinct entries: one per (group, area, kind, name); bound when every row binds
        var distinct = live.GroupBy(u => (u.Group, u.Area, u.Kind, u.Name)).Select(g => new
        {
            g.Key.Group, g.Key.Area, g.Key.Kind, g.Key.Name, Owner = g.First().Owner,
            Ok = g.All(u => u.Ok), Blocked = !g.All(u => u.Ok) && g.Where(u => !u.Ok).All(u => u.Blocked),
            Sites = g.Sum(u => u.Sites), Rows = g.Count(), Why = g.FirstOrDefault(u => !u.Ok)?.Why, BlockedBy = g.FirstOrDefault(u => u.Blocked)?.BlockedBy,
        }).ToList();
        // a type's weight is the IL sites of its members
        var typeSites = live.Where(u => !u.IsType).GroupBy(u => u.Owner).ToDictionary(g => g.Key, g => g.Sum(u => u.Sites));

        foreach (var grp in distinct.GroupBy(d => d.Group))
        {
            foreach (var area in grp.GroupBy(d => d.Area).Select(a => (a.Key, a.ToList())).Append(("(all)", grp.ToList())))
            {
                var (name, list) = area;
                var t = list.Where(d => d.Kind == "type").ToList();
                var mm = list.Where(d => d.Kind != "type").ToList();
                rep.Coverage.Add(new AreaCoverage
                {
                    Group = grp.Key, Area = name,
                    Types = t.Count, TypesBound = t.Count(d => d.Ok),
                    Members = mm.Count, MembersBound = mm.Count(d => d.Ok), MembersBlocked = mm.Count(d => d.Blocked),
                    Sites = mm.Sum(d => d.Sites), SitesBound = mm.Where(d => d.Ok).Sum(d => d.Sites), SitesBlocked = mm.Where(d => d.Blocked).Sum(d => d.Sites),
                });
            }
        }
        rep.Coverage = rep.Coverage.OrderBy(c => GroupOrder(c.Group)).ThenBy(c => c.Area == "(all)" ? 0 : 1).ThenBy(c => c.Area, StringComparer.Ordinal).ToList();

        rep.Missing = distinct.Where(d => !d.Ok).Select(d => new MissingRef
        {
            Group = d.Group, Area = d.Area, Kind = d.Kind, Owner = d.Owner, Name = d.Name, Rows = d.Rows, Blocked = d.Blocked,
            Sites = d.Kind == "type" ? typeSites.GetValueOrDefault(d.Name) : d.Sites,
            Reason = Reason(d.Why, d.Blocked, d.BlockedBy),
        }).OrderByDescending(x => x.Sites).ThenBy(x => GroupOrder(x.Group)).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();

        rep.Methods = CheckMethods(ts, mods, Mask);
        return live;
    }

    public static int GroupOrder(string g) => g switch { Areas.Xna => 0, Areas.Bcl => 1, Areas.Third => 2, _ => 3 };

    static string Reason(string why, bool blocked, string blockedBy)
    {
        if (blocked) return "blocked: its signature names a missing " + blockedBy + " type";
        if (why == null) return "";
        var u = Unresolved.Match(why);
        if (u.Success) return "type not in the layer: " + u.Groups[1].Value.Replace('+', '/');
        if (why.Contains("not found")) return "member not in the layer";
        if (why.Contains("no body")) return "declared in the layer without a body";
        return why.Length > 140 ? why[..140] + "..." : why;
    }

    static void Collect(TypeSystem ts, Cil2C.Module m, HashSet<string> internalAsm, List<RefUse> uses)
    {
        var md = m.MD;
        var names = new Names(md, internalAsm);

        var attrCtors = new HashSet<MemberReferenceHandle>();
        foreach (var cah in md.CustomAttributes)
        {
            var ca = md.GetCustomAttribute(cah);
            if (ca.Constructor.Kind == HandleKind.MemberReference) attrCtors.Add((MemberReferenceHandle)ca.Constructor);
        }

        // IL sites per MemberRef (MethodSpecs count for their method)
        var sites = new Dictionary<MemberReferenceHandle, long>();
        foreach (var mh in md.MethodDefinitions)
        {
            var def = md.GetMethodDefinition(mh);
            if (def.RelativeVirtualAddress == 0) continue;
            if ((def.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask) != System.Reflection.MethodImplAttributes.IL) continue;
            List<Instr> code;
            try { code = ILDecoder.Decode(m.PE.GetMethodBody(def.RelativeVirtualAddress).GetILBytes()); }
            catch (Exception e) when (e is CompileError or BadImageFormatException) { continue; }
            foreach (var ins in code)
            {
                int table = (int)((uint)ins.Token >> 24);
                if (ins.Token == 0 || (table != 0x0A && table != 0x2B)) continue;
                EntityHandle eh;
                try { eh = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(ins.Token); } catch (ArgumentException) { continue; }
                if (eh.Kind == HandleKind.MethodSpecification) eh = md.GetMethodSpecification((MethodSpecificationHandle)eh).Method;
                if (eh.Kind == HandleKind.MemberReference)
                {
                    var h = (MemberReferenceHandle)eh;
                    sites[h] = sites.GetValueOrDefault(h) + 1;
                }
            }
        }

        foreach (var h in md.TypeReferences)
        {
            var tr = md.GetTypeReference(h);
            string asm = ScopeAsm(md, tr.ResolutionScope);
            if (asm == null || internalAsm.Contains(asm)) continue;
            string name = names.TypeRefName(h);
            var (g, a) = Areas.Of(name, asm);
            var u = new RefUse { Kind = "type", Group = g, Area = a, Owner = name, Name = name };
            try { ts.ResolveRef(md, h); u.Ok = true; }
            catch (CompileError e) { u.Why = e.Message; }
            uses.Add(u);
        }

        foreach (var h in md.MemberReferences)
        {
            var mr = md.GetMemberReference(h);
            string asm = ParentAsm(md, mr.Parent);
            if (asm == null || internalAsm.Contains(asm)) continue;
            string owner;
            try { owner = names.ParentName(mr.Parent); } catch (Exception) { owner = "?"; }
            string mname = md.GetString(mr.Name);
            bool isMethod = mr.GetKind() == MemberReferenceKind.Method;
            string display;
            try
            {
                if (isMethod)
                {
                    var sig = mr.DecodeMethodSignature(names, null);
                    display = $"{(sig.Header.IsInstance ? "" : "static ")}{sig.ReturnType} {owner}::{mname}({string.Join(", ", sig.ParameterTypes)})";
                }
                else display = $"{mr.DecodeFieldSignature(names, null)} {owner}::{mname}";
            }
            catch (Exception) { display = owner + "::" + mname; }
            var (g, a) = Areas.Of(owner, asm);
            long n = sites.GetValueOrDefault(h);
            var u = new RefUse { Kind = isMethod ? "method" : "field", Group = g, Area = a, Owner = owner, Member = mname, Name = display, Sites = n, AttrOnly = n == 0 && attrCtors.Contains(h) };
            try
            {
                if (mr.Parent.Kind == HandleKind.TypeSpecification && isMethod && mname is ".ctor" or "Get" or "Set" or "Address"
                    && ts.DecodeTypeHandle(m, mr.Parent, GenCtx.Open) is MDArrayType)
                    u.Ok = true;   // multi-dimensional array accessors: lowered by cil2c
                else if (isMethod)
                {
                    var mi = ts.ResolveMethod(m, h, GenCtx.Open);
                    u.Ok = mi.Def.HasBody || mi.Def.RuntimeImport != null || mi.Def.IsAbstract || IsDelegateRuntime(ts, mi)
                        || (mi.Def.Owner.FullName == "System.String" && mname == ".ctor")
                        || (mi.Def.Owner.FullName == "System.Runtime.CompilerServices.RuntimeHelpers" && mname == "InitializeArray");
                    if (!u.Ok) u.Why = "declared but has no body";
                }
                else { ts.ResolveField(m, h, GenCtx.Open); u.Ok = true; }
            }
            catch (CompileError e) { u.Why = e.Message; }
            catch (Exception e) { u.Why = "xcompat: " + e.GetType().Name + ": " + e.Message; }
            if (!u.Ok && u.Why != null)
            {
                var um = Unresolved.Match(u.Why);
                if (um.Success)
                {
                    var (bg, ba) = Areas.Of(um.Groups[1].Value.Replace('+', '/'), um.Groups[2].Value);
                    if (bg != g) { u.Blocked = true; u.BlockedBy = bg + " (" + ba + ")"; }
                }
            }
            uses.Add(u);
        }
    }

    static bool IsDelegateRuntime(TypeSystem ts, MethodInst mi)
    {
        var b = ts.BaseType(mi.Owner);
        return b != null && b.Def.FullName == "System.MulticastDelegate" && (mi.Def.Name == "Invoke" || mi.Def.Name == ".ctor");
    }

    public static string ScopeAsm(MetadataReader md, EntityHandle scope)
    {
        switch (scope.Kind)
        {
            case HandleKind.AssemblyReference: return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
            case HandleKind.TypeReference: return ScopeAsm(md, md.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope);
            default: return null;   // this module, a module reference or an exported type: internal
        }
    }

    static string ParentAsm(MetadataReader md, EntityHandle parent)
    {
        switch (parent.Kind)
        {
            case HandleKind.TypeReference: return ScopeAsm(md, md.GetTypeReference((TypeReferenceHandle)parent).ResolutionScope);
            case HandleKind.TypeSpecification:
            {
                var br = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                var code = br.ReadSignatureTypeCode();
                if (code == SignatureTypeCode.GenericTypeInstance)
                {
                    br.ReadSignatureTypeCode();
                    var th = br.ReadTypeHandle();
                    return th.Kind == HandleKind.TypeReference ? ScopeAsm(md, md.GetTypeReference((TypeReferenceHandle)th).ResolutionScope) : null;
                }
                return "(arrays)";
            }
            default: return null;
        }
    }

    /// <summary>
    /// Compiles every non-generic method body of the game to C on its own (callees are not
    /// followed), like `cil2c --link-report`, and buckets the first error of each method.
    /// </summary>
    static MethodCheck CheckMethods(TypeSystem ts, List<Cil2C.Module> mods, Func<string, string> mask)
    {
        var res = new MethodCheck();
        var c = new Compiler(ts);
        var buckets = new Dictionary<string, (int n, long il)>();
        foreach (var m in mods)
        {
            foreach (var h in m.MD.TypeDefinitions)
            {
                var d = ts.GetDef(m, h);
                bool genericType = false;
                for (var e = d; e != null; e = e.Enclosing) if (e.Arity > 0) genericType = true;
                foreach (var md in d.Methods)
                {
                    if (!md.HasBody) continue;
                    if (genericType || md.Arity > 0) { res.Skipped++; continue; }
                    if ((md.Def.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask) != System.Reflection.MethodImplAttributes.IL)
                    {
                        res.Failed++;   // native body of a mixed-mode assembly
                        buckets.TryGetValue("native method body (mixed-mode assembly)", out var nv);
                        buckets["native method body (mixed-mode assembly)"] = (nv.n + 1, nv.il);
                        continue;
                    }
                    int il;
                    try { il = m.PE.GetMethodBody(md.Def.RelativeVirtualAddress).Size; } catch (BadImageFormatException) { il = 0; }
                    string bucket = null;
                    try { new MethodCompiler(c, ts.Method(ts.Inst(d, null), md, null)).Compile(); }
                    catch (CompileError e) { bucket = Bucket(e.Message, mask); }
                    catch (Exception e) { bucket = "cil2c internal error: " + e.GetType().Name; }
                    if (bucket == null) { res.Compiled++; res.CompiledIL += il; continue; }
                    res.Failed++; res.FailedIL += il;
                    buckets.TryGetValue(bucket, out var v);
                    buckets[bucket] = (v.n + 1, v.il + il);
                }
            }
        }
        res.Buckets = buckets.Select(kv => new Bucket { Reason = kv.Key, Methods = kv.Value.n, ILBytes = kv.Value.il })
            .OrderByDescending(b => b.Methods).ThenBy(b => b.Reason, StringComparer.Ordinal).ToList();
        return res;
    }

    static string Bucket(string msg, Func<string, string> mask)
    {
        var mm = Regex.Matches(msg, @"IL_[0-9A-F]{4} \w+: ");
        string tail = mm.Count > 0 ? msg[(mm[^1].Index + mm[^1].Length)..] : msg;
        var t = Unresolved.Match(tail);
        if (t.Success)
        {
            var (g, a) = Areas.Of(t.Groups[1].Value.Replace('+', '/'), t.Groups[2].Value);
            return $"missing type ({g}: {a})";
        }
        var f = Regex.Match(tail, @"method ([^\s:]+)::(\S+) .* not found");
        if (f.Success) { var (g, a) = Areas.Of(f.Groups[1].Value.Replace('+', '/'), ""); return $"missing member ({g}: {a})"; }
        var fl = Regex.Match(tail, @"field ([^\s:]+)::(\S+) not found");
        if (fl.Success) { var (g, a) = Areas.Of(fl.Groups[1].Value.Replace('+', '/'), ""); return $"missing field ({g}: {a})"; }
        if (tail.Contains("exception filters")) return "unsupported: exception filter (catch ... when)";
        var op = Regex.Match(tail, @"opcode (\w+) is not supported");
        if (op.Success) return "unsupported opcode: " + op.Groups[1].Value.ToLowerInvariant();
        if (tail.Contains("explicit layout")) return "unsupported: explicit-layout struct";
        if (tail.Contains("ldtoken of methods")) return "unsupported: ldtoken of a method";
        if (tail.Contains("BeginInvoke/EndInvoke")) return "unsupported: delegate BeginInvoke/EndInvoke";
        if (tail.Contains("no IL body and no [RuntimeImport]")) return "callee without a body (P/Invoke or extern)";
        if (tail.Contains("lower bounds")) return "unsupported: array with non-zero lower bounds";
        string s = mask(tail);
        return "other: " + (s.Length > 120 ? s[..120] + "..." : s);
    }

    /// <summary>Signature types as display names; types of the game's own assemblies are masked.</summary>
    sealed class Names : ISignatureTypeProvider<string, object>
    {
        readonly MetadataReader md;
        readonly HashSet<string> internalAsm;
        public Names(MetadataReader md, HashSet<string> internalAsm) { this.md = md; this.internalAsm = internalAsm; }
        public string TypeRefName(TypeReferenceHandle h)
        {
            var tr = md.GetTypeReference(h);
            string n = md.GetString(tr.Name), ns = md.GetString(tr.Namespace);
            if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return TypeRefName((TypeReferenceHandle)tr.ResolutionScope) + "/" + n;
            return ns.Length > 0 ? ns + "." + n : n;
        }
        bool Internal(TypeReferenceHandle h)
        {
            var asm = ScopeAsm(md, md.GetTypeReference(h).ResolutionScope);
            return asm == null || internalAsm.Contains(asm);
        }
        public string ParentName(EntityHandle h) => h.Kind switch
        {
            HandleKind.TypeReference => TypeRefName((TypeReferenceHandle)h),
            HandleKind.TypeSpecification => md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(this, null),
            _ => "<program type>",
        };
        public string GetArrayType(string e, ArrayShape s) => e + "[" + new string(',', s.Rank - 1) + "]";
        public string GetByReferenceType(string e) => e + "&";
        public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
        public string GetGenericInstantiation(string g, ImmutableArray<string> args) => g;
        public string GetGenericMethodParameter(object c, int i) => "!!" + i;
        public string GetGenericTypeParameter(object c, int i) => "!" + i;
        public string GetModifiedType(string mod, string t, bool req) => t;
        public string GetPinnedType(string e) => e;
        public string GetPointerType(string e) => e + "*";
        public string GetPrimitiveType(PrimitiveTypeCode c) => c switch
        {
            PrimitiveTypeCode.Boolean => "bool", PrimitiveTypeCode.Char => "char", PrimitiveTypeCode.SByte => "sbyte", PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "short", PrimitiveTypeCode.UInt16 => "ushort", PrimitiveTypeCode.Int32 => "int", PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long", PrimitiveTypeCode.UInt64 => "ulong", PrimitiveTypeCode.Single => "float", PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.IntPtr => "IntPtr", PrimitiveTypeCode.UIntPtr => "UIntPtr", PrimitiveTypeCode.Object => "object", PrimitiveTypeCode.String => "string",
            PrimitiveTypeCode.Void => "void", PrimitiveTypeCode.TypedReference => "TypedReference", _ => c.ToString(),
        };
        public string GetSZArrayType(string e) => e + "[]";
        public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => "<program type>";
        public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => Internal(h) ? "<program type>" : TypeRefName(h);
        public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => r.GetTypeSpecification(h).DecodeSignature(this, c);
    }
}
