using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace CilSurface;

/// <summary>Reads one managed assembly and measures what it uses.</summary>
public sealed partial class Analyzer
{
    // ---------------------------------------------------------------- opcode table
    static readonly Dictionary<ushort, OpCode> Ops =
        typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(OpCode))
            .Select(f => (OpCode)f.GetValue(null)!)
            .Where(o => !o.Name!.StartsWith("prefix", StringComparison.Ordinal))
            .ToDictionary(o => unchecked((ushort)o.Value));

    /// <summary>All real CIL opcodes in encoding order (one-byte then 0xFE xx).</summary>
    public static IEnumerable<OpCode> AllOpcodes => Ops.OrderBy(k => k.Key).Select(k => k.Value);

    static int OperandSize(OperandType t) => t switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => -1,
        _ => 4,
    };

    // ---------------------------------------------------------------- state
    readonly string path;
    readonly byte[] bytes;
    readonly PEReader pe;
    readonly MetadataReader md;
    readonly SigProvider prov;
    public readonly Surface S = new();

    // signature-level counters (set by SigProvider while Record == true)
    public long PointerSigs, FnPtrSigs, PinnedLocals, VolatileModreqs, TypedRefSigs;
    readonly Dictionary<string, InstOut> insts = new();
    readonly SortedSet<string> mdArrays = new(StringComparer.Ordinal);

    // per-row data, index = metadata row number (1-based; [0] unused)
    string[] tdName = null!, tdKind = null!, tdMasked = null!;
    MethodSignature<TN>?[] mSig = null!;
    string[] mName = null!;          // display name of each game method (JSON only)
    TypeRefRow[] tr = null!;
    MemberRefRow[] mr = null!;
    TypeSpecRow[] ts = null!;
    MethodSpecRow[] msp = null!;
    readonly Dictionary<string, long> opHist = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> catchTypes = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> attrTypes = new(StringComparer.Ordinal);
    readonly HashSet<string> delegateOwners = new(StringComparer.Ordinal);
    readonly HashSet<int> ldstrTokens = new();

    // IL-level counters
    long gameMethodCallSites, gameFieldTokenUses, gameTypeTokenUses, memberRefSites, methodSpecSites;
    long gvmCallSites, gvmLdvirtftnSites, callvirtExternalGenericSites, ldftnGeneric, ldvirtftnGeneric;
    long delegateCtorSites, delegateCtorVirtualSites, delegateInvokeSites, asyncDelegateSites;
    long tryRegions, catchRegions, filterRegions, finallyRegions, faultRegions, methodsWithEH, catchAllObject;
    long localsInitMethods, nonVirtualCallsToVirtual;
    int maxEhPerMethod;

    sealed class TypeRefRow
    {
        public string Name = "", Asm = "", Group = "";
        public byte Raw;                 // 0x11 valuetype, 0x12 class, 0 unseen
        public long IL, Sig, Catch, Attr;
        public int Derived, Implementing;
    }

    sealed class MemberRefRow
    {
        public string Kind = "", Asm = "", Group = "", Owner = "", OwnerMasked = "", Name = "";
        public string SigFull = "", SigMasked = "", Category = "";
        public string? ParentInst;       // masked parent instantiation when the parent is a TypeSpec
        public bool OwnerGame, IsDelegateCtor;
        public List<string> Params = new();
        public long IL;
        public readonly Dictionary<string, long> ByOp = new(StringComparer.Ordinal);
        public readonly HashSet<int> Users = new();
        public readonly HashSet<string> MethodInsts = new(StringComparer.Ordinal);
        public int AttrUses, ImplUses;
    }

    sealed class TypeSpecRow
    {
        public TN Name;
        public string HeadAsm = "";
        public int HeadTypeRef;          // row in TypeRef table or 0
        public bool HeadIsGame, IsArray;
        public long IL;
        public int MemberParents;
    }

    sealed class MethodSpecRow
    {
        public string Full = "", Masked = "", Asm = "";
        public bool TargetVirtual;
        public long IL;
        public readonly Dictionary<string, long> ByOp = new(StringComparer.Ordinal);
    }

    public Analyzer(string path)
    {
        this.path = path;
        bytes = File.ReadAllBytes(path);
        pe = new PEReader(ImmutableArray.Create(bytes));
        if (!pe.HasMetadata) throw new InvalidOperationException("not a managed assembly");
        md = pe.GetMetadataReader();
        prov = new SigProvider(this);
    }

    // ================================================================= names
    public string TypeDefName(TypeDefinitionHandle h)
    {
        int row = MetadataTokens.GetRowNumber(h);
        if (tdName != null && tdName[row] != null) return tdName[row];
        var td = md.GetTypeDefinition(h);
        var name = md.GetString(td.Name);
        var decl = td.GetDeclaringType();
        if (!decl.IsNil) return TypeDefName(decl) + "/" + name;
        var ns = md.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    public string TypeDefMasked(TypeDefinitionHandle h)
    {
        int row = MetadataTokens.GetRowNumber(h);
        if (tdMasked != null && tdMasked[row] != null) return tdMasked[row];
        return "<game type>";
    }

    public string TypeRefName(TypeReferenceHandle h)
    {
        var t = md.GetTypeReference(h);
        var name = md.GetString(t.Name);
        if (t.ResolutionScope.Kind == HandleKind.TypeReference)
            return TypeRefName((TypeReferenceHandle)t.ResolutionScope) + "/" + name;
        var ns = md.GetString(t.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    string TypeRefAsm(TypeReferenceHandle h)
    {
        var t = md.GetTypeReference(h);
        var sc = t.ResolutionScope;
        return sc.Kind switch
        {
            HandleKind.AssemblyReference => md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)sc).Name),
            HandleKind.TypeReference => TypeRefAsm((TypeReferenceHandle)sc),
            HandleKind.ModuleReference => "module:" + md.GetString(md.GetModuleReference((ModuleReferenceHandle)sc).Name),
            HandleKind.ModuleDefinition => "(this module)",
            _ => "(unresolved)",
        };
    }

    public static string GroupOf(string asm) =>
        asm is "mscorlib" or "System" or "System.Core" ? "BCL"
        : asm.StartsWith("Microsoft.Xna.Framework", StringComparison.Ordinal) ? "XNA"
        : asm == "(game)" ? "Game" : "Other";

    public void NoteTypeRefKind(TypeReferenceHandle h, byte raw)
    {
        if (tr == null) return;
        var r = tr[MetadataTokens.GetRowNumber(h)];
        if (raw is 0x11 or 0x12) r.Raw = raw;
    }

    public void NoteSigMention(TypeReferenceHandle h)
    {
        if (tr == null) return;
        tr[MetadataTokens.GetRowNumber(h)].Sig++;
    }

    public void NoteMdArray(TN t) => mdArrays.Add(t.Masked);

    public void NoteInst(TN t, TN head, ImmutableArray<TN> args)
    {
        if (insts.ContainsKey(t.Full)) return;
        insts[t.Full] = new InstOut
        {
            Type = t.Full,
            Masked = t.Masked,
            Head = head.Masked,
            HeadIsGame = head.Masked.StartsWith("<game", StringComparison.Ordinal),
            HasValueTypeArg = args.Any(x => x.VT),
            IsOpen = t.Full.Contains('!'),
        };
    }

    static string FmtMethod(string name, MethodSignature<TN> s, bool masked)
    {
        var ps = string.Join(", ", s.ParameterTypes.Select(p => masked ? p.Masked : p.Full));
        if (s.Header.CallingConvention == SignatureCallingConvention.VarArgs) ps += ", ...";
        var gen = s.GenericParameterCount > 0
            ? "<" + string.Join(",", Enumerable.Range(0, s.GenericParameterCount).Select(i => "!!" + i)) + ">"
            : "";
        return (s.Header.IsInstance ? "" : "static ") + (masked ? s.ReturnType.Masked : s.ReturnType.Full)
               + " " + name + gen + "(" + ps + ")";
    }

    // ================================================================= run
    public Surface Run()
    {
        Input();
        Prepare();
        Signatures();
        MemberRefs();
        IL();
        TypeLevel();
        Attributes();
        Output();
        return S;
    }

    void Input()
    {
        var a = md.GetAssemblyDefinition();
        var ep = pe.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress;
        string epName = "";
        if (ep != 0 && (ep >> 24) == 0x06)
        {
            var m = md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(ep & 0xFFFFFF));
            epName = md.GetString(m.Name);
        }
        S.Input = new InputInfo
        {
            File = Path.GetFileName(path),
            Size = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            AssemblyName = md.GetString(a.Name) + ", Version=" + a.Version,
            MetadataVersion = md.MetadataVersion,
            EntryPoint = epName,
            Machine = pe.PEHeaders.CoffHeader.Machine.ToString(),
            CorFlags = pe.PEHeaders.CorHeader.Flags.ToString(),
            Tool = "tools/cilsurface (System.Reflection.Metadata " +
                   typeof(MetadataReader).Assembly.GetName().Version + ")",
        };
    }

    void Prepare()
    {
        int nTd = md.GetTableRowCount(TableIndex.TypeDef);
        tdName = new string[nTd + 1];
        tdKind = new string[nTd + 1];
        tdMasked = new string[nTd + 1];
        for (int i = 1; i <= nTd; i++)
            tdName[i] = TypeDefName(MetadataTokens.TypeDefinitionHandle(i));
        for (int i = 1; i <= nTd; i++)
        {
            var td = md.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(i));
            string kind;
            if ((td.Attributes & TypeAttributes.Interface) != 0) kind = "interface";
            else
            {
                kind = BaseName(td.BaseType) switch
                {
                    "System.Enum" => "enum",
                    "System.ValueType" => "struct",
                    "System.MulticastDelegate" or "System.Delegate" => "delegate",
                    _ => "class",
                };
            }
            tdKind[i] = kind;
            int gp = td.GetGenericParameters().Count;
            tdMasked[i] = "<game " + kind + (gp > 0 ? "`" + gp : "") + ">";
        }

        int nTr = md.GetTableRowCount(TableIndex.TypeRef);
        tr = new TypeRefRow[nTr + 1];
        for (int i = 1; i <= nTr; i++)
        {
            var h = MetadataTokens.TypeReferenceHandle(i);
            var asm = TypeRefAsm(h);
            tr[i] = new TypeRefRow { Name = TypeRefName(h), Asm = asm, Group = GroupOf(asm) };
        }

        mr = new MemberRefRow[md.GetTableRowCount(TableIndex.MemberRef) + 1];
        ts = new TypeSpecRow[md.GetTableRowCount(TableIndex.TypeSpec) + 1];
        msp = new MethodSpecRow[md.GetTableRowCount(TableIndex.MethodSpec) + 1];
        int nM = md.GetTableRowCount(TableIndex.MethodDef);
        mSig = new MethodSignature<TN>?[nM + 1];
        mName = new string[nM + 1];
    }

    string BaseName(EntityHandle b) => b.IsNil ? "" : b.Kind switch
    {
        HandleKind.TypeReference => TypeRefName((TypeReferenceHandle)b),
        HandleKind.TypeDefinition => TypeDefName((TypeDefinitionHandle)b),
        _ => "(spec)",
    };

    /// <summary>For a TypeSpec, the generic type definition it instantiates (or nil), and whether it is an array.</summary>
    (EntityHandle head, bool isArray) SpecHead(TypeSpecificationHandle h)
    {
        var br = md.GetBlobReader(md.GetTypeSpecification(h).Signature);
        byte code = br.ReadByte();
        if (code == 0x15) // GENERICINST
        {
            br.ReadByte(); // CLASS / VALUETYPE
            return (br.ReadTypeHandle(), false);
        }
        return (default, code is 0x14 or 0x1D);
    }

    // ================================================================= signatures (each row once)
    void Signatures()
    {
        prov.Record = true;

        for (int i = 1; i < ts.Length; i++)
        {
            var h = MetadataTokens.TypeSpecificationHandle(i);
            var name = md.GetTypeSpecification(h).DecodeSignature(prov, null);
            var (head, isArr) = SpecHead(h);
            var row = new TypeSpecRow { Name = name, IsArray = isArr };
            if (head.Kind == HandleKind.TypeReference && !head.IsNil)
            {
                row.HeadTypeRef = MetadataTokens.GetRowNumber(head);
                row.HeadAsm = tr[row.HeadTypeRef].Asm;
            }
            else if (head.Kind == HandleKind.TypeDefinition && !head.IsNil) { row.HeadIsGame = true; row.HeadAsm = "(game)"; }
            else row.HeadAsm = isArr ? "(array)" : "(other)";
            ts[i] = row;
        }

        foreach (var fh in md.FieldDefinitions)
            md.GetFieldDefinition(fh).DecodeSignature(prov, null);

        foreach (var mh in md.MethodDefinitions)
        {
            int row = MetadataTokens.GetRowNumber(mh);
            var m = md.GetMethodDefinition(mh);
            var sig = m.DecodeSignature(prov, null);
            mSig[row] = sig;
            mName[row] = tdName[MetadataTokens.GetRowNumber(m.GetDeclaringType())] + "::" + md.GetString(m.Name)
                         + "(" + string.Join(", ", sig.ParameterTypes.Select(p => p.Full)) + ")";
        }

        for (int i = 1; i < mr.Length; i++)
        {
            var r = md.GetMemberReference(MetadataTokens.MemberReferenceHandle(i));
            var row = new MemberRefRow { Name = md.GetString(r.Name) };
            if (r.GetKind() == MemberReferenceKind.Method)
            {
                var s = r.DecodeMethodSignature(prov, null);
                row.Kind = "method";
                row.SigFull = FmtMethod(row.Name, s, false);
                row.SigMasked = FmtMethod(row.Name, s, true);
                row.Params = s.ParameterTypes.Select(p => p.Full).ToList();
            }
            else
            {
                var t = r.DecodeFieldSignature(prov, null);
                row.Kind = "field";
                row.SigFull = t.Full + " " + row.Name;
                row.SigMasked = t.Masked + " " + row.Name;
            }
            mr[i] = row;
        }

        for (int i = 1; i < msp.Length; i++)
        {
            var spec = md.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(i));
            var args = spec.DecodeSignature(prov, null);
            msp[i] = new MethodSpecRow
            {
                Full = "<" + string.Join(", ", args.Select(x => x.Full)) + ">",
                Masked = "<" + string.Join(", ", args.Select(x => x.Masked)) + ">",
            };
        }

        int nSig = md.GetTableRowCount(TableIndex.StandAloneSig);
        for (int i = 1; i <= nSig; i++)
        {
            var s = md.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(i));
            if (s.GetKind() == StandaloneSignatureKind.LocalVariables) s.DecodeLocalSignature(prov, null);
            else s.DecodeMethodSignature(prov, null);
        }

        prov.Record = false;
    }

    // ================================================================= member refs: owners & categories
    void MemberRefs()
    {
        for (int i = 1; i < mr.Length; i++)
        {
            var r = md.GetMemberReference(MetadataTokens.MemberReferenceHandle(i));
            var row = mr[i];
            var p = r.Parent;
            switch (p.Kind)
            {
                case HandleKind.TypeReference:
                {
                    var t = tr[MetadataTokens.GetRowNumber(p)];
                    row.Owner = row.OwnerMasked = t.Name; row.Asm = t.Asm;
                    break;
                }
                case HandleKind.TypeSpecification:
                {
                    var s = ts[MetadataTokens.GetRowNumber(p)];
                    s.MemberParents++;
                    row.ParentInst = s.Name.Masked;
                    if (s.HeadTypeRef != 0)
                    {
                        var t = tr[s.HeadTypeRef];
                        row.Owner = row.OwnerMasked = t.Name; row.Asm = t.Asm;
                    }
                    else if (s.HeadIsGame)
                    {
                        var (head, _) = SpecHead((TypeSpecificationHandle)p);
                        int hr = MetadataTokens.GetRowNumber(head);
                        row.Owner = tdName[hr]; row.OwnerMasked = tdMasked[hr]; row.Asm = "(game)"; row.OwnerGame = true;
                    }
                    else if (s.IsArray)
                    {
                        row.Owner = "array " + s.Name.Full; row.OwnerMasked = "array " + s.Name.Masked; row.Asm = "mscorlib";
                    }
                    else { row.Owner = row.OwnerMasked = s.Name.Masked; row.Asm = "(other)"; }
                    break;
                }
                case HandleKind.TypeDefinition:
                {
                    int hr = MetadataTokens.GetRowNumber(p);
                    row.Owner = tdName[hr]; row.OwnerMasked = tdMasked[hr]; row.Asm = "(game)"; row.OwnerGame = true;
                    break;
                }
                case HandleKind.MethodDefinition:
                {
                    var m = md.GetMethodDefinition((MethodDefinitionHandle)p);
                    int hr = MetadataTokens.GetRowNumber(m.GetDeclaringType());
                    row.Owner = tdName[hr]; row.OwnerMasked = tdMasked[hr]; row.Asm = "(game)"; row.OwnerGame = true;
                    break;
                }
                case HandleKind.ModuleReference:
                    row.Owner = row.OwnerMasked = "<module>";
                    row.Asm = "module:" + md.GetString(md.GetModuleReference((ModuleReferenceHandle)p).Name);
                    break;
            }
            row.Group = GroupOf(row.Asm);
            row.IsDelegateCtor = row.Kind == "method" && row.Name == ".ctor" && row.Params.Count == 2
                                 && row.Params[0] == "object" && row.Params[1] == "IntPtr";
            if (row.IsDelegateCtor) delegateOwners.Add(row.Owner);
            row.Category = Category(row.Owner, row.Name);
        }
        for (int i = 1; i < tdKind.Length; i++)
            if (tdKind[i] == "delegate") delegateOwners.Add(tdName[i]);
    }

    static readonly HashSet<string> EnumReflection = new() { "GetValues", "GetNames", "GetName", "Parse", "IsDefined", "ToObject", "GetUnderlyingType", "Format" };

    static string Category(string owner, string name)
    {
        if (owner.StartsWith("System.Threading.", StringComparison.Ordinal)) return "threading";
        if (owner.StartsWith("System.Reflection.", StringComparison.Ordinal) || owner is "System.Type" or "System.Activator"
            or "System.RuntimeTypeHandle" or "System.RuntimeMethodHandle" or "System.RuntimeFieldHandle"
            || (owner == "System.Object" && name == "GetType")
            || (owner == "System.Enum" && EnumReflection.Contains(name))
            || (owner is "System.Delegate" && name is "CreateDelegate" or "DynamicInvoke" or "get_Method"))
            return "reflection";
        if (owner.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal)) return "interop";
        if (owner == "System.Runtime.CompilerServices.RuntimeHelpers") return "runtimehelpers";
        if (owner == "System.GC") return "gc";
        return "";
    }
}
