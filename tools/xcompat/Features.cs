using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Cil2C;
using MethodAttributes = System.Reflection.MethodAttributes;
using TypeAttributes = System.Reflection.TypeAttributes;

namespace XCompat;

/// <summary>
/// Hard CIL features: tools/cilsurface's counts for each game assembly, each with what cil2c
/// does with it today (docs/COMPILER.md), plus a few counts cilsurface does not split out.
/// </summary>
public static class Features
{
    sealed record Rule(string Status, string Note);

    // keyed by cilsurface's feature name (tools/cilsurface/Analyzer.Output.cs)
    static readonly Dictionary<string, Rule> Rules = new(StringComparer.Ordinal)
    {
        ["generic types defined by the game"] = new("supported", "monomorphized"),
        ["generic methods defined by the game"] = new("supported", "monomorphized"),
        ["generic virtual methods defined (virtual + own type parameters)"] = new("unsupported", "cil2c has no generic virtual methods"),
        ["callvirt sites to a generic virtual game method"] = new("unsupported", "generic virtual call"),
        ["ldvirtftn sites to a generic virtual game method"] = new("unsupported", "generic virtual call"),
        ["callvirt sites to an instantiated external generic method"] = new("partial", "binds when the replacement method is not virtual (ContentManager.Load<T> is not)"),
        ["constrained. prefixes"] = new("supported", "resolved at compile time"),
        ["methods with exception handling"] = new("supported", "setjmp/longjmp frames"),
        ["catch clauses"] = new("supported", ""),
        ["filter clauses"] = new("unsupported", "exception filters (catch ... when)"),
        ["finally clauses"] = new("supported", ""),
        ["fault clauses"] = new("supported", ""),
        ["ldftn"] = new("supported", ""),
        ["ldvirtftn"] = new("supported", ""),
        ["delegate constructions (newobj of a delegate .ctor)"] = new("supported", ""),
        ["BeginInvoke/EndInvoke call sites"] = new("unsupported", "asynchronous delegates"),
        ["calli"] = new("unsupported", "indirect calls through function pointers"),
        ["localloc"] = new("unsupported", "stackalloc"),
        ["unmanaged pointer types in signatures"] = new("supported", "ldind/stind, pointers are C pointers"),
        ["function pointer types in signatures"] = new("partial", "typed as IntPtr; calling one needs calli"),
        ["pinned locals"] = new("supported", "the collector never moves objects"),
        ["cpblk / initblk"] = new("supported", "memmove / memset"),
        ["jmp"] = new("unsupported", ""),
        ["arglist"] = new("unsupported", "varargs"),
        ["mkrefany / refanyval / refanytype"] = new("unsupported", "TypedReference"),
        ["fields with RVA data (array initializers)"] = new("supported", "decoded at compile time"),
        ["tail. prefixes"] = new("supported", "ignored"),
        ["static constructors (.cctor)"] = new("supported", ""),
        ["finalizers (Finalize overrides)"] = new("partial", "finalizers never run"),
        ["explicit method impls (MethodImpl rows)"] = new("supported", ""),
        ["multi-dimensional array types"] = new("supported", ""),
        ["volatile. prefixes"] = new("supported", "ignored (one thread)"),
        ["overflow-checked arithmetic/conversions (*.ovf*)"] = new("supported", ""),
        ["threading API call sites (System.Threading.*)"] = new("partial", "Thread.Start runs the body synchronously; Monitor is a no-op"),
        ["[MethodImpl(Synchronized)] methods"] = new("partial", "no locking (one thread)"),
        ["reflection API call sites"] = new("partial", "minimal Type/Assembly/MethodInfo; Invoke only of registered static members"),
        ["P/Invoke methods (pinvokeimpl)"] = new("unsupported", "native DLL calls: each needs a [RuntimeImport] replacement"),
        ["internalcall methods"] = new("unsupported", ""),
        ["System.Runtime.InteropServices call sites"] = new("partial", "Marshal/GCHandle exist only where the corlib has them"),
    };

    static readonly string[] Shown =
    {
        "generic virtual methods defined (virtual + own type parameters)", "callvirt sites to a generic virtual game method",
        "ldvirtftn sites to a generic virtual game method", "callvirt sites to an instantiated external generic method",
        "filter clauses", "fault clauses", "BeginInvoke/EndInvoke call sites", "calli", "localloc", "unmanaged pointer types in signatures",
        "function pointer types in signatures", "pinned locals", "jmp", "arglist", "mkrefany / refanyval / refanytype",
        "finalizers (Finalize overrides)", "threading API call sites (System.Threading.*)", "[MethodImpl(Synchronized)] methods",
        "reflection API call sites", "System.Runtime.InteropServices call sites", "P/Invoke methods (pinvokeimpl)", "internalcall methods",
        "generic types defined by the game", "generic methods defined by the game", "multi-dimensional array types",
        "methods with exception handling", "ldftn",
    };

    /// <summary>Size, P/Invoke, calli and layout counts of one assembly (own pass over its metadata and IL).</summary>
    public static AsmInfo Probe(string path, string role)
    {
        var a = new AsmInfo { File = Path.GetFileName(path), Role = role, Size = new FileInfo(path).Length };
        try
        {
            var bytes = File.ReadAllBytes(path);
            a.Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            using var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(bytes));
            if (pe.PEHeaders.CorHeader == null || !pe.HasMetadata) return a;
            a.Managed = true;
            a.ILOnly = (pe.PEHeaders.CorHeader.Flags & CorFlags.ILOnly) != 0;
            var md = pe.GetMetadataReader();
            if (md.IsAssembly) a.AssemblyName = md.GetString(md.GetAssemblyDefinition().Name);
            foreach (var ah in md.AssemblyReferences) a.References.Add(md.GetString(md.GetAssemblyReference(ah).Name));
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                string name = md.GetString(td.Name);
                if (name != "<Module>") a.Types++;
                if ((td.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout && !IsPrivateImpl(md, td)
                    && td.GetFields().Any(fh => md.GetFieldDefinition(fh).GetOffset() >= 0))
                    a.ExplicitLayoutWithOffsets++;
            }
            foreach (var mh in md.MethodDefinitions)
            {
                var def = md.GetMethodDefinition(mh);
                a.Methods++;
                if ((def.Attributes & MethodAttributes.PinvokeImpl) != 0)
                {
                    var imp = def.GetImport();
                    string dll = imp.Module.IsNil ? "?" : md.GetString(md.GetModuleReference(imp.Module).Name);
                    a.PInvokeDlls[dll] = a.PInvokeDlls.GetValueOrDefault(dll) + 1;
                }
                if (def.RelativeVirtualAddress == 0) continue;
                if ((def.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask) != System.Reflection.MethodImplAttributes.IL) continue;
                a.MethodsWithBody++;
                byte[] il;
                try { il = pe.GetMethodBody(def.RelativeVirtualAddress).GetILBytes(); } catch (BadImageFormatException) { continue; }
                a.ILBytes += il.Length;
                List<Instr> code;
                try { code = ILDecoder.Decode(il); } catch (CompileError) { continue; }
                a.Instructions += code.Count;
                foreach (var ins in code)
                {
                    if (ins.Op == ILOpCode.Calli) a.Calli++;
                    if (ins.Op == ILOpCode.Ldtoken)
                    {
                        int table = (int)((uint)ins.Token >> 24);
                        if (table is 0x06 or 0x2B) a.LdtokenMethod++;
                        else if (table == 0x0A)
                        {
                            var mr = md.GetMemberReference((MemberReferenceHandle)System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(ins.Token));
                            if (mr.GetKind() == MemberReferenceKind.Method) a.LdtokenMethod++;
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { }
        return a;
    }

    static bool IsPrivateImpl(MetadataReader md, TypeDefinition td)
    {
        if (md.GetString(td.Name).StartsWith("__StaticArrayInitTypeSize", StringComparison.Ordinal)) return true;
        var decl = td.GetDeclaringType();
        return !decl.IsNil && md.GetString(md.GetTypeDefinition(decl).Name).StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal);
    }

    public static void Run(Report rep, List<AsmInfo> game, List<string> gamePaths, List<RefUse> uses)
    {
        var agg = new Dictionary<string, FeatureRow>(StringComparer.Ordinal);
        for (int i = 0; i < gamePaths.Count; i++)
        {
            CilSurface.Surface s;
            try { s = new CilSurface.Analyzer(gamePaths[i]).Run(); }
            catch (Exception e) { rep.Notes.Add($"cilsurface failed on {Path.GetFileName(gamePaths[i])}: {e.GetType().Name}: {e.Message}"); continue; }
            foreach (var f in s.Features)
            {
                if (!Rules.TryGetValue(f.Name, out var rule) || !Shown.Contains(f.Name)) continue;
                if (!agg.TryGetValue(f.Name, out var row))
                    agg[f.Name] = row = new FeatureRow { Area = f.Area, Name = f.Name, Status = rule.Status, Note = rule.Note };
                row.Count += f.Count;
                if (f.Count > 0 && !string.IsNullOrEmpty(f.Detail) && f.Area is "runtime" or "generics" && f.Name != "generic types defined by the game")
                    row.Detail = (row.Detail.Length > 0 ? row.Detail + "; " : "") + (gamePaths.Count > 1 ? Path.GetFileName(gamePaths[i]) + ": " : "") + Shorten(f.Detail);
            }
        }
        foreach (var name in Shown) if (agg.TryGetValue(name, out var r)) rep.Features.Add(r);

        void Extra(string area, string name, long count, string status, string note, string detail = "") =>
            rep.Features.Add(new FeatureRow { Area = area, Name = name, Count = count, Status = status, Note = note, Detail = detail });
        Extra("unsafe", "ldtoken of a method", game.Sum(a => a.LdtokenMethod), "unsupported", "");
        Extra("unsafe", "explicit-layout types with field offsets (unions)", game.Sum(a => a.ExplicitLayoutWithOffsets), "unsupported", "explicit-layout structs");
        Extra("unsafe", "mixed-mode assemblies (native code inside, not IL only)", game.Count(a => a.Managed && !a.ILOnly), "unsupported", "C++/CLI: the native half cannot be compiled from CIL");

        long Sites(Func<RefUse, bool> p) => uses.Where(u => !u.IsType && p(u)).Sum(u => u.Sites);
        string Top(Func<RefUse, bool> p) => string.Join(", ", uses.Where(u => !u.IsType && u.Sites > 0 && p(u)).GroupBy(u => Areas.ShortName(u.Owner) + "." + u.Member)
            .OrderByDescending(g => g.Sum(u => u.Sites)).Take(6).Select(g => $"{g.Key} {g.Sum(u => u.Sites)}"));
        Func<RefUse, bool> emit = u => u.Owner.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) || u.Owner.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal);
        Extra("runtime", "Reflection.Emit / expression-tree call sites", Sites(emit), "unsupported", "code generation at run time", Top(emit));
        Func<RefUse, bool> ser = u => u.Owner is "System.Xml.Serialization.XmlSerializer" or "System.Runtime.Serialization.Formatters.Binary.BinaryFormatter"
            or "System.Runtime.Serialization.DataContractSerializer" or "System.Runtime.Serialization.Json.DataContractJsonSerializer";
        Extra("runtime", "reflection-based serializer call sites", Sites(ser), "unsupported", "XmlSerializer/BinaryFormatter need field metadata at run time", Top(ser));
        Func<RefUse, bool> tasks = u => u.Owner.StartsWith("System.Threading.Tasks.", StringComparison.Ordinal) || u.Owner.StartsWith("System.Runtime.CompilerServices.Async", StringComparison.Ordinal);
        Extra("runtime", "Task / async call sites", Sites(tasks), "unsupported", "no Task scheduler in the corlib", Top(tasks));
        Func<RefUse, bool> dyn = u => u.Owner.StartsWith("Microsoft.CSharp.RuntimeBinder.", StringComparison.Ordinal);
        Extra("runtime", "C# dynamic call sites", Sites(dyn), "unsupported", "", Top(dyn));
    }

    static string Shorten(string s) => s.Length > 300 ? s[..300] + "..." : s;
}
