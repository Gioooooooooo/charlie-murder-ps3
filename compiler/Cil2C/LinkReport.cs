using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace Cil2C;

/// <summary>
/// `cil2c --link-report program.exe lib.dll...`: how many of the program's references to
/// other assemblies (TypeRefs, MemberRefs, weighted by IL sites) bind by name to the given
/// libraries. Only framework names are printed; types defined by the program itself show up
/// as "&lt;program type&gt;", so the report can be published for a copyrighted program.
/// </summary>
public static class LinkReport
{
    sealed class Ref
    {
        public string Assembly, Name; public bool Ok; public string Why; public int Sites; public bool IsType;
        // not bound only because a type from another assembly (e.g. an XNA type argument) is missing
        public bool Blocked => !Ok && Why != null && Why.Contains("from [") && !Why.Contains("from [" + Assembly + "]");
    }

    public static int Run(string program, List<string> libs, string mdOut)
    {
        var ts = new TypeSystem(new[] { program }.Concat(libs).ToList());
        var m = ts.Modules[0];
        var md = m.MD;
        var names = new NameProvider(md);
        var refs = new List<Ref>();
        var memberRefInfo = new Dictionary<MemberReferenceHandle, Ref>();

        foreach (var h in md.TypeReferences)
        {
            var tr = md.GetTypeReference(h);
            var r = new Ref { IsType = true, Assembly = ScopeName(md, tr.ResolutionScope), Name = names.TypeRefName(h) };
            try { ts.ResolveRef(md, h); r.Ok = true; }
            catch (CompileError e) { r.Why = e.Message; }
            refs.Add(r);
        }

        foreach (var h in md.MemberReferences)
        {
            var mr = md.GetMemberReference(h);
            var r = new Ref { Assembly = ParentAssembly(md, mr.Parent) };
            string pname;
            try { pname = names.ParentName(mr.Parent); } catch (Exception) { pname = "?"; }
            string mname = md.GetString(mr.Name);
            bool isMethod = mr.GetKind() == MemberReferenceKind.Method;
            if (isMethod)
            {
                var sig = mr.DecodeMethodSignature(names, null);
                r.Name = $"{(sig.Header.IsInstance ? "" : "static ")}{sig.ReturnType} {pname}::{mname}({string.Join(", ", sig.ParameterTypes)})";
            }
            else r.Name = $"{mr.DecodeFieldSignature(names, null)} {pname}::{mname}";
            if (r.Assembly == null) continue;   // member of a program-defined type (e.g. vararg MemberRef)
            try
            {
                if (mr.Parent.Kind == HandleKind.TypeSpecification &&
                    ts.DecodeTypeHandle(m, mr.Parent, GenCtx.Open) is MDArrayType && isMethod && mname is ".ctor" or "Get" or "Set" or "Address")
                    r.Ok = true;   // multi-dimensional array accessors: lowered by cil2c
                else if (isMethod)
                {
                    var mi = ts.ResolveMethod(m, h, GenCtx.Open);
                    r.Ok = mi.Def.HasBody || mi.Def.RuntimeImport != null || mi.Def.IsAbstract || IsDelegateRuntime(ts, mi)
                        || (mi.Def.Owner.FullName == "System.String" && mname == ".ctor")          // lowered to String.Ctor
                        || (mi.Def.Owner.FullName == "System.Runtime.CompilerServices.RuntimeHelpers" && mname == "InitializeArray");
                    if (!r.Ok) r.Why = "declared but has no body";
                }
                else { ts.ResolveField(m, h, GenCtx.Open); r.Ok = true; }
            }
            catch (CompileError e) { r.Why = e.Message; }
            refs.Add(r);
            memberRefInfo[h] = r;
        }

        // IL sites per MemberRef (call, newobj, ldfld, ldftn, ...; MethodSpecs count for their method)
        foreach (var mh in md.MethodDefinitions)
        {
            var def = md.GetMethodDefinition(mh);
            if (def.RelativeVirtualAddress == 0) continue;
            var body = m.PE.GetMethodBody(def.RelativeVirtualAddress);
            foreach (var ins in ILDecoder.Decode(body.GetILBytes()))
            {
                int table = (int)((uint)ins.Token >> 24);
                if (table != 0x0A && table != 0x2B) continue;   // MemberRef / MethodSpec only
                var eh = MetadataTokens.EntityHandle(ins.Token);
                if (eh.Kind == HandleKind.MethodSpecification) eh = md.GetMethodSpecification((MethodSpecificationHandle)eh).Method;
                if (eh.Kind == HandleKind.MemberReference && memberRefInfo.TryGetValue((MemberReferenceHandle)eh, out var r)) r.Sites++;
            }
        }

        var sb = new StringBuilder();
        var types = refs.Where(r => r.IsType).ToList();
        var members = refs.Where(r => !r.IsType).ToList();
        sb.AppendLine($"Link report: {Path.GetFileName(program)} against {string.Join(", ", libs.Select(Path.GetFileName))}");
        sb.AppendLine();
        sb.AppendLine("MemberRef rows are counted (one member can have several rows, one per generic instantiation of its type).");
        sb.AppendLine("*Blocked*: the member exists in the library but its row names a type argument from an assembly that is still missing (usually XNA).");
        sb.AppendLine();
        sb.AppendLine("| Referenced assembly | TypeRefs bound | MemberRefs bound | blocked | IL sites bound | IL sites blocked |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var g in refs.GroupBy(r => r.Assembly).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var t = g.Where(r => r.IsType).ToList(); var mm = g.Where(r => !r.IsType).ToList();
            sb.AppendLine($"| `{g.Key}` | {t.Count(r => r.Ok)} / {t.Count} | {mm.Count(r => r.Ok)} / {mm.Count} | {mm.Count(r => r.Blocked)} | {mm.Where(r => r.Ok).Sum(r => r.Sites):N0} / {mm.Sum(r => r.Sites):N0} | {mm.Where(r => r.Blocked).Sum(r => r.Sites):N0} |");
        }
        sb.AppendLine($"| **total** | **{types.Count(r => r.Ok)} / {types.Count}** | **{members.Count(r => r.Ok)} / {members.Count}** | **{members.Count(r => r.Blocked)}** | **{members.Where(r => r.Ok).Sum(r => r.Sites):N0} / {members.Sum(r => r.Sites):N0}** | **{members.Where(r => r.Blocked).Sum(r => r.Sites):N0}** |");
        sb.AppendLine();
        foreach (var g in refs.Where(r => !r.Ok && !r.Blocked).GroupBy(r => r.Assembly).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var distinct = g.GroupBy(r => (r.IsType, r.Name)).Select(x => (x.Key.IsType, x.Key.Name, Sites: x.Sum(r => r.Sites))).ToList();
            sb.AppendLine($"Missing from `{g.Key}` ({distinct.Count(x => x.IsType)} types, {distinct.Count(x => !x.IsType)} distinct members):");
            sb.AppendLine();
            foreach (var r in distinct.OrderBy(r => r.IsType ? 0 : 1).ThenByDescending(r => r.Sites).ThenBy(r => r.Name, StringComparer.Ordinal))
                sb.AppendLine($"- {(r.IsType ? "type " : "")}`{r.Name}`{(r.IsType ? "" : $" ({r.Sites} IL sites)")}");
            sb.AppendLine();
        }
        CheckMethods(ts, m, sb);
        Console.Write(sb.ToString());
        if (mdOut != null) File.WriteAllText(mdOut, sb.ToString());
        return 0;
    }

    /// <summary>
    /// Compiles every non-generic method body of the program to C in isolation and buckets the
    /// failures. Messages are masked: program type names become "&lt;program type&gt;".
    /// </summary>
    static void CheckMethods(TypeSystem ts, Module m, StringBuilder sb)
    {
        var c = new Compiler(ts);
        var progNames = m.MD.TypeDefinitions.Select(h => ts.GetDef(m, h).FullName).Where(n => n.Length > 2 && n != "<Module>")
            .OrderByDescending(n => n.Length).ToList();
        string Mask(string s)
        {
            foreach (var n in progNames) if (s.Contains(n)) s = s.Replace(n, "<program type>");
            return s;
        }
        int ok = 0, fail = 0, generic = 0, okIl = 0, failIl = 0;
        var buckets = new Dictionary<string, (int n, int il)>();
        foreach (var h in m.MD.TypeDefinitions)
        {
            var d = ts.GetDef(m, h);
            bool genericType = false;
            for (var e = d; e != null; e = e.Enclosing) if (e.Arity > 0) genericType = true;
            foreach (var md in d.Methods)
            {
                if (!md.HasBody) continue;
                if (genericType || md.Arity > 0) { generic++; continue; }
                int il = m.PE.GetMethodBody(md.Def.RelativeVirtualAddress).Size;
                string bucket = null;
                try { new MethodCompiler(c, ts.Method(ts.Inst(d, null), md, null)).Compile(); }
                catch (CompileError e) { bucket = Classify(e.Message, Mask); }
                catch (Exception e) { bucket = "cil2c internal error: " + e.GetType().Name; }
                if (bucket == null) { ok++; okIl += il; continue; }
                fail++; failIl += il;
                buckets.TryGetValue(bucket, out var v);
                buckets[bucket] = (v.n + 1, v.il + il);
            }
        }
        sb.AppendLine("## Method bodies");
        sb.AppendLine();
        sb.AppendLine($"Every non-generic method body of the program compiled to C on its own (callees are not followed):");
        sb.AppendLine($"**{ok:N0} of {ok + fail:N0} compile** ({okIl:N0} of {okIl + failIl:N0} body bytes); {generic:N0} bodies in generic types/methods not checked.");
        sb.AppendLine();
        sb.AppendLine("| First error in the method | Methods | Body bytes |");
        sb.AppendLine("| --- | ---: | ---: |");
        foreach (var kv in buckets.OrderByDescending(k => k.Value.n).ThenBy(k => k.Key, StringComparer.Ordinal))
            sb.AppendLine($"| {kv.Key.Replace("|", "\\|")} | {kv.Value.n:N0} | {kv.Value.il:N0} |");
        sb.AppendLine();
    }

    static string Classify(string msg, Func<string, string> mask)
    {
        // innermost reason: text after the last "IL_xxxx <Op>: "
        var mm = System.Text.RegularExpressions.Regex.Matches(msg, @"IL_[0-9A-F]{4} \w+: ");
        string tail = mm.Count > 0 ? msg.Substring(mm[mm.Count - 1].Index + mm[mm.Count - 1].Length) : msg;
        var t = System.Text.RegularExpressions.Regex.Match(tail, @"unresolved type ([\w.`+]+) \(referenced by [^)]* from \[([\w.]+)\]");
        if (t.Success)
            return t.Groups[2].Value.StartsWith("Microsoft.Xna") ? "type from `" + t.Groups[2].Value + "` (XNA layer not written yet)" : "missing type `" + mask(t.Groups[1].Value) + "`";
        var f = System.Text.RegularExpressions.Regex.Match(tail, @"method ([\w.`+]+)::(\S+) .* not found");
        if (f.Success) return "missing member `" + mask(f.Groups[1].Value) + "::" + f.Groups[2].Value + "`";
        return mask(tail.Length > 160 ? tail.Substring(0, 160) + "..." : tail);
    }

    static bool IsDelegateRuntime(TypeSystem ts, MethodInst mi)
    {
        var b = ts.BaseType(mi.Owner);
        return b != null && b.Def.FullName == "System.MulticastDelegate" && (mi.Def.Name == "Invoke" || mi.Def.Name == ".ctor");
    }

    static string ScopeName(MetadataReader md, EntityHandle scope)
    {
        switch (scope.Kind)
        {
            case HandleKind.AssemblyReference: return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
            case HandleKind.TypeReference: return ScopeName(md, md.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope);
            default: return "(" + scope.Kind + ")";
        }
    }

    static string ParentAssembly(MetadataReader md, EntityHandle parent)
    {
        switch (parent.Kind)
        {
            case HandleKind.TypeReference: return ScopeName(md, md.GetTypeReference((TypeReferenceHandle)parent).ResolutionScope);
            case HandleKind.TypeSpecification:
                {
                    // the assembly of the generic type definition / array element
                    var br = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                    var code = br.ReadSignatureTypeCode();
                    if (code == SignatureTypeCode.GenericTypeInstance)
                    {
                        br.ReadSignatureTypeCode();
                        var th = br.ReadTypeHandle();
                        return th.Kind == HandleKind.TypeReference ? ScopeName(md, md.GetTypeReference((TypeReferenceHandle)th).ResolutionScope) : null;
                    }
                    return "(arrays)";
                }
            default: return null;
        }
    }

    /// <summary>Signature types as display names; program-defined types are masked.</summary>
    sealed class NameProvider : ISignatureTypeProvider<string, object>
    {
        readonly MetadataReader md;
        public NameProvider(MetadataReader md) { this.md = md; }
        public string TypeRefName(TypeReferenceHandle h)
        {
            var tr = md.GetTypeReference(h);
            string n = md.GetString(tr.Name), ns = md.GetString(tr.Namespace);
            if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return TypeRefName((TypeReferenceHandle)tr.ResolutionScope) + "/" + n;
            return ns.Length > 0 ? ns + "." + n : n;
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
        public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => TypeRefName(h);
        public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => r.GetTypeSpecification(h).DecodeSignature(this, c);
    }
}
