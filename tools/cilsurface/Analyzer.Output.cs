using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace CilSurface;

// Turns the collected rows into the Surface model.
public sealed partial class Analyzer
{
    static bool IsArrayOwner(string owner) => owner.StartsWith("array ", StringComparison.Ordinal);

    void Output()
    {
        foreach (var ah in md.AssemblyReferences)
        {
            var a = md.GetAssemblyReference(ah);
            var name = md.GetString(a.Name);
            S.AssemblyRefs.Add(new AsmRefOut
            {
                Name = name,
                Version = a.Version.ToString(),
                PublicKeyToken = Convert.ToHexString(md.GetBlobBytes(a.PublicKeyOrToken)).ToLowerInvariant(),
                Group = GroupOf(name),
            });
        }
        int nModRef = md.GetTableRowCount(TableIndex.ModuleRef);
        for (int i = 1; i <= nModRef; i++)
            S.ModuleRefs.Add(md.GetString(md.GetModuleReference(MetadataTokens.ModuleReferenceHandle(i)).Name));

        // ---- grouped member APIs: one entry per (assembly, owner definition, kind, signature)
        var groups = new Dictionary<string, (ApiOut api, HashSet<int> users)>(StringComparer.Ordinal);
        for (int i = 1; i < mr.Length; i++)
        {
            var r = mr[i];
            var key = r.Asm + "|" + r.OwnerMasked + "|" + r.Kind + "|" + r.SigMasked;
            if (!groups.TryGetValue(key, out var e))
            {
                e = (new ApiOut
                {
                    Group = r.Group, Assembly = r.Asm, Type = r.OwnerMasked, Kind = r.Kind, Name = r.Name,
                    Signature = r.SigFull, SignatureMasked = r.SigMasked, Category = r.Category,
                }, new HashSet<int>());
                groups[key] = e;
            }
            var api = e.api;
            api.MemberRefRows++;
            api.ILSites += r.IL;
            foreach (var kv in r.ByOp) api.ByOpcode[kv.Key] = api.ByOpcode.GetValueOrDefault(kv.Key) + kv.Value;
            e.users.UnionWith(r.Users);
            api.AttributeUses += r.AttrUses;
            api.MethodImplUses += r.ImplUses;
            if (r.ParentInst != null && !api.TypeInstantiations.Contains(r.ParentInst)) api.TypeInstantiations.Add(r.ParentInst);
            foreach (var mi in r.MethodInsts) if (!api.MethodInstantiations.Contains(mi)) api.MethodInstantiations.Add(mi);
        }
        foreach (var (api, users) in groups.Values)
        {
            api.UsingMethodCount = users.Count;
            api.UsedBy = users.Select(u => mName[u]).OrderBy(x => x, StringComparer.Ordinal).ToList();
            api.TypeInstantiations.Sort(StringComparer.Ordinal);
            api.MethodInstantiations.Sort(StringComparer.Ordinal);
        }
        S.Members = groups.Values.Select(v => v.api)
            .OrderBy(a => a.Group, StringComparer.Ordinal).ThenBy(a => a.Assembly, StringComparer.Ordinal)
            .ThenBy(a => a.Type, StringComparer.Ordinal).ThenBy(a => a.Kind, StringComparer.Ordinal)
            .ThenBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.SignatureMasked, StringComparer.Ordinal).ToList();

        foreach (var a in S.AssemblyRefs)
        {
            var rows = mr.Skip(1).Where(r => r.Asm == a.Name && !IsArrayOwner(r.Owner)).ToList();
            a.TypeRefs = tr.Skip(1).Count(t => t.Asm == a.Name);
            a.MemberRefRows = rows.Count;
            a.DistinctMembers = S.Members.Count(m => m.Assembly == a.Name && !IsArrayOwner(m.Type));
            a.ILSites = rows.Sum(r => r.IL);
            a.UsingMethods = rows.SelectMany(r => r.Users).Distinct().Count();
        }

        S.TypeRefs = Enumerable.Range(1, tr.Length - 1).Select(i =>
        {
            var t = tr[i];
            return new TypeRefOut
            {
                Assembly = t.Asm, Group = t.Group, Name = t.Name,
                Kind = t.Raw == 0x11 ? "valuetype" : t.Raw == 0x12 ? "class" : "unknown",
                ILTokenUses = t.IL, SignatureMentions = t.Sig,
                DistinctMembers = S.Members.Count(m => m.Type == t.Name && m.Assembly == t.Asm),
                MemberILSites = mr.Skip(1).Where(r => !r.OwnerGame && r.Owner == t.Name && r.Asm == t.Asm).Sum(r => r.IL),
                GameTypesDerived = t.Derived, GameTypesImplementing = t.Implementing,
                CatchClauses = (int)t.Catch, AttributeUses = (int)t.Attr,
            };
        }).OrderBy(t => t.Group, StringComparer.Ordinal).ThenBy(t => t.Assembly, StringComparer.Ordinal)
          .ThenBy(t => t.Name, StringComparer.Ordinal).ToList();

        S.TypeSpecs = ts.Skip(1).Select(s => new TypeSpecOut
        {
            Type = s.Name.Full, Masked = s.Name.Masked, HeadAssembly = s.HeadAsm, ILUses = s.IL, MemberRefParents = s.MemberParents,
        }).OrderBy(s => s.Masked, StringComparer.Ordinal).ThenBy(s => s.Type, StringComparer.Ordinal).ToList();

        for (int i = 1; i < msp.Length; i++)
        {
            var spec = md.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(i));
            var t = ResolveMethod(spec.Method);
            var s = msp[i];
            if (t.MemberRef != 0)
            {
                var r = mr[t.MemberRef];
                s.Asm = r.Asm;
                s.Full = r.Owner + "::" + r.Name + s.Full;
                s.Masked = r.OwnerMasked + "::" + (r.OwnerGame ? "<game method>" : r.Name) + s.Masked;
            }
            else if (t.MethodDef != 0)
            {
                var m = md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(t.MethodDef));
                s.Asm = "(game)";
                s.TargetVirtual = t.Virtual;
                s.Full = t.Owner + "::" + t.Name + s.Full;
                s.Masked = tdMasked[MetadataTokens.GetRowNumber(m.GetDeclaringType())] + "::<game method>" + s.Masked;
            }
            S.MethodSpecs.Add(new MethodSpecOut
            {
                Method = s.Full, Masked = s.Masked, TargetAssembly = s.Asm, TargetIsVirtual = s.TargetVirtual,
                ILUses = s.IL, ByOpcode = new Dictionary<string, long>(s.ByOp),
            });
        }
        S.MethodSpecs = S.MethodSpecs.OrderBy(x => x.Masked, StringComparer.Ordinal).ThenBy(x => x.Method, StringComparer.Ordinal).ToList();

        S.GenericInstantiations = insts.Values.OrderBy(x => x.Masked, StringComparer.Ordinal).ThenBy(x => x.Type, StringComparer.Ordinal).ToList();
        S.MultiDimArrayTypes = mdArrays.ToList();

        foreach (var op in AllOpcodes) S.Opcodes[op.Name!] = opHist.GetValueOrDefault(op.Name!);

        S.FrameworkBaseTypes = bases.Select(kv => new BaseOut { Base = kv.Key, DirectGameSubclasses = kv.Value.direct, AllGameDescendants = kv.Value.all })
            .OrderByDescending(b => b.AllGameDescendants).ThenBy(b => b.Base, StringComparer.Ordinal).ToList();
        S.FrameworkInterfaces = ifaces.Select(kv => new IfaceOut { Interface = kv.Key, GameTypes = kv.Value })
            .OrderByDescending(b => b.GameTypes).ThenBy(b => b.Interface, StringComparer.Ordinal).ToList();
        S.FrameworkOverrides = overrides.Select(kv => new OverrideOut { FrameworkRoot = kv.Key.Item1, Method = kv.Key.Item2, GameOverrides = kv.Value })
            .OrderBy(o => o.FrameworkRoot, StringComparer.Ordinal).ThenByDescending(o => o.GameOverrides).ThenBy(o => o.Method, StringComparer.Ordinal).ToList();
        S.CustomAttributes = attrTypes.Select(kv => new CountOut { Name = kv.Key, Count = kv.Value })
            .OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        S.CatchTypes = catchTypes.Select(kv => new CountOut { Name = kv.Key, Count = kv.Value })
            .OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        S.LargestMethods = sizes.OrderByDescending(x => x.ILBytes).Take(50).ToList();

        Features();
    }

    long Op(string n) => opHist.GetValueOrDefault(n);

    static string Tally(IEnumerable<KeyValuePair<string, long>> d) =>
        string.Join(", ", d.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value}"));

    long CatSites(string cat, string? ownerPrefix = null) =>
        mr.Skip(1).Where(r => r.Category == cat && (ownerPrefix == null || r.Owner.StartsWith(ownerPrefix, StringComparison.Ordinal))).Sum(r => r.IL);

    string CatDetail(string cat, bool byMember) =>
        string.Join(", ", mr.Skip(1).Where(r => r.Category == cat && r.IL > 0)
            .GroupBy(r => byMember ? ShortType(r.Owner) + "." + r.Name : ShortType(r.Owner))
            .OrderByDescending(x => x.Sum(r => r.IL)).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{x.Key} {x.Sum(r => r.IL)}"));

    static string ShortType(string full)
    {
        int lt = full.IndexOf('`');
        string head = lt >= 0 ? full[..lt] : full;
        int dot = head.LastIndexOf('.');
        return dot >= 0 ? full[(dot + 1)..] : full;
    }

    void Features()
    {
        var f = S.Features;
        void Add(string area, string name, long count, string detail = "") =>
            f.Add(new FeatureOut { Area = area, Name = name, Count = count, Detail = detail });
        var g = S.Game;

        Add("generics", "generic types defined by the game", g.GenericTypes);
        Add("generics", "generic methods defined by the game", g.GenericMethods);
        Add("generics", "generic virtual methods defined (virtual + own type parameters)", gvmDefs, $"{genericVirtualInIfaces} of them in interfaces");
        Add("generics", "callvirt sites to a generic virtual game method", gvmCallSites);
        Add("generics", "ldvirtftn sites to a generic virtual game method", gvmLdvirtftnSites);
        Add("generics", "callvirt sites to an instantiated external generic method", callvirtExternalGenericSites);
        Add("generics", "distinct generic instantiations in signatures", insts.Count,
            $"{insts.Values.Count(x => x.HasValueTypeArg)} with a value-type argument, {insts.Values.Count(x => x.IsOpen)} open (contain !n or !!n), {insts.Values.Count(x => x.HeadIsGame)} of game generic types");
        Add("generics", "TypeSpec rows", ts.Length - 1, $"{ts.Skip(1).Sum(x => x.IL)} IL token uses");
        Add("generics", "MethodSpec rows", msp.Length - 1, $"{methodSpecSites} IL call/ldftn sites");
        Add("generics", "constrained. prefixes", Op("constrained."), "targets: " + Tally(constrainedTargets));

        Add("exceptions", "methods with exception handling", methodsWithEH, $"max {maxEhPerMethod} clauses in one method");
        Add("exceptions", "protected (try) regions", tryRegions);
        Add("exceptions", "catch clauses", catchRegions, $"{catchAllObject} catch System.Object");
        Add("exceptions", "filter clauses", filterRegions);
        Add("exceptions", "finally clauses", finallyRegions);
        Add("exceptions", "fault clauses", faultRegions);
        Add("exceptions", "throw", Op("throw"), $"rethrow {Op("rethrow")}");
        Add("exceptions", "leave / leave.s", Op("leave") + Op("leave.s"));

        Add("delegates", "delegate types defined by the game", g.Delegates);
        Add("delegates", "ldftn", Op("ldftn"), $"{ldftnGeneric} on a generic method instantiation");
        Add("delegates", "ldvirtftn", Op("ldvirtftn"), $"{ldvirtftnGeneric} on a generic method instantiation");
        Add("delegates", "delegate constructions (newobj of a delegate .ctor)", delegateCtorSites, $"{delegateCtorVirtualSites} directly after ldvirtftn; types: {Tally(delegateKinds)}");
        Add("delegates", "delegate Invoke call sites", delegateInvokeSites);
        Add("delegates", "BeginInvoke/EndInvoke call sites", asyncDelegateSites);
        Add("delegates", "events defined by the game", g.Events);

        Add("unsafe", "calli", Op("calli"));
        Add("unsafe", "localloc", Op("localloc"));
        Add("unsafe", "unmanaged pointer types in signatures", PointerSigs);
        Add("unsafe", "function pointer types in signatures", FnPtrSigs);
        Add("unsafe", "pinned locals", PinnedLocals);
        Add("unsafe", "cpblk / initblk", Op("cpblk") + Op("initblk"));
        Add("unsafe", "unaligned. prefixes", Op("unaligned."));
        Add("unsafe", "jmp", Op("jmp"));
        Add("unsafe", "arglist", Op("arglist"));
        Add("unsafe", "mkrefany / refanyval / refanytype", Op("mkrefany") + Op("refanyval") + Op("refanytype"), $"{TypedRefSigs} TypedReference in signatures");
        Add("unsafe", "explicit-layout types", g.ExplicitLayoutTypes, $"{g.FieldsWithExplicitOffset} fields with explicit offset");
        Add("unsafe", "fields with RVA data (array initializers)", g.FieldsWithRva, $"{g.FieldRvaBytes} bytes");
        Add("unsafe", "tail. prefixes", Op("tail."));

        Add("types", "static constructors (.cctor)", cctors, $"{beforeFieldInit} types marked beforefieldinit");
        Add("types", "finalizers (Finalize overrides)", finalizers);
        Add("types", "explicit method impls (MethodImpl rows)", g.ExplicitMethodImpls, $"{explicitImplsOfFramework} implement a framework member");
        Add("types", "multi-dimensional array types", mdArrays.Count, string.Join(", ", mdArrays));
        Add("types", "box", Op("box"), $"unbox {Op("unbox")}, unbox.any {Op("unbox.any")}");
        Add("types", "isinst / castclass", Op("isinst") + Op("castclass"), $"isinst {Op("isinst")}, castclass {Op("castclass")}");
        Add("types", "call (non-virtual) to a virtual game method", nonVirtualCallsToVirtual, "base.X() calls and calls on sealed/value receivers");
        Add("types", "volatile. prefixes", Op("volatile."), $"followed by: {Tally(prefixNext.Where(k => k.Key.StartsWith("volatile. ")).ToDictionary(k => k.Key[10..], k => k.Value))}; {VolatileModreqs} modreq(IsVolatile) in signatures");
        Add("types", "overflow-checked arithmetic/conversions (*.ovf*)", opHist.Where(k => k.Key.Contains(".ovf")).Sum(k => k.Value));
        Add("types", "ckfinite", Op("ckfinite"));
        Add("types", "switch", Op("switch"));

        Add("runtime", "threading API call sites (System.Threading.*)", CatSites("threading"), CatDetail("threading", true));
        Add("runtime", "  System.Threading.Monitor", CatSites("threading", "System.Threading.Monitor"));
        Add("runtime", "  System.Threading.Interlocked", CatSites("threading", "System.Threading.Interlocked"));
        Add("runtime", "  System.Threading.Thread", CatSites("threading", "System.Threading.Thread"));
        Add("runtime", "[MethodImpl(Synchronized)] methods", synchronizedMethods);
        Add("runtime", "reflection API call sites", CatSites("reflection"), CatDetail("reflection", true));
        Add("runtime", "ldtoken", Op("ldtoken"));
        Add("runtime", "RuntimeHelpers call sites", CatSites("runtimehelpers"), CatDetail("runtimehelpers", true));
        Add("runtime", "System.GC call sites", CatSites("gc"), CatDetail("gc", true));
        Add("runtime", "System.Runtime.InteropServices call sites", CatSites("interop"), CatDetail("interop", true));
        Add("runtime", "P/Invoke methods (pinvokeimpl)", pinvokeMethods, S.ModuleRefs.Count > 0 ? "ModuleRefs: " + string.Join(", ", S.ModuleRefs) : "no ModuleRef rows");
        Add("runtime", "internalcall methods", internalCallMethods);
        Add("runtime", "runtime-implemented methods (delegate members)", g.RuntimeImplementedMethods);

        Add("calls", "call/newobj/ldftn sites to game-defined methods", gameMethodCallSites);
        Add("calls", "IL uses of MemberRefs (framework members and game generic instantiations)", memberRefSites);
        Add("calls", "IL uses of game fields", gameFieldTokenUses);
        Add("calls", "IL type tokens naming game types", gameTypeTokenUses);
        Add("calls", "ldstr", Op("ldstr"), $"{ldstrTokens.Count} distinct string literals");
        Add("calls", "methods with localsinit", localsInitMethods);
    }
}
