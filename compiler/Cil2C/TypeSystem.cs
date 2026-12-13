// Type system over System.Reflection.Metadata: loads every input assembly, resolves
// TypeRef/MemberRef by *name* across all of them (so references to System.Runtime,
// System.Console, mscorlib... bind to whatever assembly defines the type), and
// produces closed (fully instantiated) types and methods.
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Cil2C;

public sealed class CompileError : Exception { public CompileError(string m) : base(m) { } }

public sealed class Module
{
    public readonly string Path; public readonly PEReader PE; public readonly MetadataReader MD; public readonly string Name; public readonly int Index;
    public Module(string path, int index)
    {
        Path = path; Index = index;
        PE = new PEReader(File.OpenRead(path));
        if (!PE.HasMetadata) throw new CompileError($"{path} is not a .NET assembly");
        MD = PE.GetMetadataReader();
        Name = MD.IsAssembly ? MD.GetString(MD.GetAssemblyDefinition().Name) : System.IO.Path.GetFileNameWithoutExtension(path);
    }
}

/// <summary>Generic context: type arguments of the enclosing type (T) and method (M). null = open.</summary>
public readonly record struct GenCtx(TType[] T, TType[] M)
{
    public static readonly GenCtx Open = new(null, null);
}

public abstract class TType { public string Key = ""; public override string ToString() => Key; }
public sealed class NamedType : TType { public TypeDefInfo Def; public TType[] Args; }
public sealed class ArrayType : TType { public TType Elem; }
/// <summary>Multi-dimensional array T[,] (rank >= 2, zero lower bounds).</summary>
public sealed class MDArrayType : TType { public TType Elem; public int Rank; }
public sealed class PtrType : TType { public TType Elem; }
public sealed class ByRefType : TType { public TType Elem; }
public sealed class GenParamType : TType { public bool IsMethod; public int Index; }

public sealed class TypeDefInfo
{
    public Module M; public TypeDefinitionHandle H; public TypeDefinition Def;
    public string Namespace, Name, FullName; public TypeDefInfo Enclosing;
    public int Arity; public TypeAttributes Attr;
    public bool NameIsAmbiguous;
    public readonly List<FieldDefInfo> Fields = new();
    public readonly List<MethodDefInfo> Methods = new();
    public bool IsInterface => (Attr & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface;
    public bool IsSealed => (Attr & TypeAttributes.Sealed) != 0;
    public bool IsAbstract => (Attr & TypeAttributes.Abstract) != 0;
    public bool BeforeFieldInit => (Attr & TypeAttributes.BeforeFieldInit) != 0;
    public bool IsExplicitLayout => (Attr & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout;
    public override string ToString() => FullName;
}

public sealed class FieldDefInfo
{
    public TypeDefInfo Owner; public FieldDefinitionHandle H; public FieldDefinition Def; public string Name; public FieldAttributes Attr;
    public bool IsStatic => (Attr & FieldAttributes.Static) != 0;
    public bool IsLiteral => (Attr & FieldAttributes.Literal) != 0;
    public bool HasRva => (Attr & FieldAttributes.HasFieldRVA) != 0;
    public override string ToString() => Owner.FullName + "::" + Name;
}

public sealed class MethodDefInfo
{
    public TypeSystem TS; public TypeDefInfo Owner; public MethodDefinitionHandle H; public MethodDefinition Def;
    public string Name; public MethodAttributes Attr; public int Arity; public int Token;
    public bool IsStatic => (Attr & MethodAttributes.Static) != 0;
    public bool IsVirtual => (Attr & MethodAttributes.Virtual) != 0;
    public bool IsAbstract => (Attr & MethodAttributes.Abstract) != 0;
    public bool IsFinal => (Attr & MethodAttributes.Final) != 0;
    public bool IsNewSlot => (Attr & MethodAttributes.VtableLayoutMask) == MethodAttributes.NewSlot;
    public bool HasBody => Def.RelativeVirtualAddress != 0;
    MethodSignature<TType> openSig; bool haveSig; string openKey; bool importDone; string import;
    /// <summary>Signature with generic parameters left as !n / !!n (used for matching and mangling).</summary>
    public MethodSignature<TType> OpenSig
    {
        get { if (!haveSig) { openSig = Def.DecodeSignature(TS.Provider, GenCtx.Open); haveSig = true; } return openSig; }
    }
    public string OpenKey => openKey ??= TypeSystem.SigKey(OpenSig);
    /// <summary>C symbol from [Cil2C.Runtime.RuntimeImport("sym")], or null.</summary>
    public string RuntimeImport
    {
        get { if (!importDone) { import = TS.FindRuntimeImport(this); importDone = true; } return import; }
    }
    public override string ToString() => Owner.FullName + "::" + Name;
}

/// <summary>A method of a closed type, with closed method type arguments.</summary>
public sealed class MethodInst
{
    public NamedType Owner; public MethodDefInfo Def; public TType[] MArgs; public MethodSignature<TType> Sig; public string Key;
    public GenCtx Ctx => new(Owner.Args, MArgs);
    public override string ToString() => Key;
}

public sealed class FieldRef { public NamedType Owner; public FieldDefInfo Def; public TType Type; }

public sealed class TypeSystem
{
    public readonly List<Module> Modules = new();
    readonly Dictionary<MetadataReader, Module> byReader = new();
    readonly Dictionary<(int, TypeDefinitionHandle), TypeDefInfo> defs = new();
    readonly List<TypeDefInfo> defList = new();
    readonly Dictionary<(int, MethodDefinitionHandle), MethodDefInfo> mdefs = new();
    readonly Dictionary<(int, FieldDefinitionHandle), FieldDefInfo> fdefs = new();
    readonly Dictionary<string, TypeDefInfo> byName = new();
    readonly Dictionary<(int, TypeReferenceHandle), TypeDefInfo> refCache = new();
    readonly Dictionary<string, TType> interned = new();
    readonly Dictionary<string, MethodInst> methodCache = new();
    readonly Dictionary<TypeDefInfo, TypeDefInfo> baseDefCache = new();
    public readonly SigProvider Provider;
    public readonly Module Corlib;

    static readonly HashSet<string> PrimNames = new() { "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "IntPtr", "UIntPtr" };

    public TypeSystem(IList<string> paths)
    {
        Provider = new SigProvider(this);
        foreach (var p in paths) { var m = new Module(p, Modules.Count); Modules.Add(m); byReader[m.MD] = m; }
        foreach (var m in Modules) foreach (var h in m.MD.TypeDefinitions) GetDef(m, h);
        foreach (var d in defList)
        {
            if (byName.ContainsKey(d.FullName)) d.NameIsAmbiguous = true; else byName[d.FullName] = d;
        }
        if (!byName.TryGetValue("System.Object", out var obj))
            throw new CompileError("no input assembly defines System.Object (pass the cil2c corlib, runtime/corlib)");
        Corlib = obj.M;
    }

    public Module ModuleOf(MetadataReader r) => byReader[r];

    public TypeDefInfo GetDef(Module m, TypeDefinitionHandle h)
    {
        if (defs.TryGetValue((m.Index, h), out var d)) return d;
        var td = m.MD.GetTypeDefinition(h);
        d = new TypeDefInfo { M = m, H = h, Def = td, Namespace = m.MD.GetString(td.Namespace), Name = m.MD.GetString(td.Name), Attr = td.Attributes };
        defs[(m.Index, h)] = d;
        var dt = td.GetDeclaringType();
        if (!dt.IsNil) { d.Enclosing = GetDef(m, dt); d.FullName = d.Enclosing.FullName + "+" + d.Name; }
        else d.FullName = d.Namespace.Length > 0 ? d.Namespace + "." + d.Name : d.Name;
        d.Arity = td.GetGenericParameters().Count;
        defList.Add(d);
        foreach (var fh in td.GetFields())
        {
            var fd = m.MD.GetFieldDefinition(fh);
            var fi = new FieldDefInfo { Owner = d, H = fh, Def = fd, Name = m.MD.GetString(fd.Name), Attr = fd.Attributes };
            d.Fields.Add(fi); fdefs[(m.Index, fh)] = fi;
        }
        foreach (var mh in td.GetMethods())
        {
            var md = m.MD.GetMethodDefinition(mh);
            var mi = new MethodDefInfo { TS = this, Owner = d, H = mh, Def = md, Name = m.MD.GetString(md.Name), Attr = md.Attributes, Arity = md.GetGenericParameters().Count, Token = MetadataTokens.GetToken(mh) };
            d.Methods.Add(mi); mdefs[(m.Index, mh)] = mi;
        }
        return d;
    }

    public MethodDefInfo GetMethodDef(Module m, MethodDefinitionHandle h) => mdefs[(m.Index, h)];
    public FieldDefInfo GetFieldDef(Module m, FieldDefinitionHandle h) => fdefs[(m.Index, h)];

    public TypeDefInfo ResolveRef(MetadataReader r, TypeReferenceHandle h)
    {
        var m = byReader[r];
        if (refCache.TryGetValue((m.Index, h), out var d)) return d;
        var tr = r.GetTypeReference(h);
        string name = r.GetString(tr.Name), ns = r.GetString(tr.Namespace), full;
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            full = ResolveRef(r, (TypeReferenceHandle)tr.ResolutionScope).FullName + "+" + name;
        else full = ns.Length > 0 ? ns + "." + name : name;
        if (!byName.TryGetValue(full, out d))
        {
            string scope = tr.ResolutionScope.Kind == HandleKind.AssemblyReference
                ? r.GetString(r.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name) : "?";
            throw new CompileError($"unresolved type {full} (referenced by {m.Name} from [{scope}]); add it to the corlib");
        }
        refCache[(m.Index, h)] = d;
        return d;
    }

    public NamedType Inst(TypeDefInfo d, TType[] args)
    {
        args ??= Array.Empty<TType>();
        var key = d.M.Index + ":" + d.FullName + (args.Length > 0 ? "<" + string.Join(",", args.Select(a => a.Key)) + ">" : "");
        if (interned.TryGetValue(key, out var e)) return (NamedType)e;
        var n = new NamedType { Key = key, Def = d, Args = args };
        interned[key] = n;
        return n;
    }
    T Intern<T>(T t) where T : TType
    {
        if (interned.TryGetValue(t.Key, out var e)) return (T)e;
        interned[t.Key] = t;
        return t;
    }
    public ArrayType SZArray(TType e) => Intern(new ArrayType { Key = e.Key + "[]", Elem = e });
    public MDArrayType MDArray(TType e, int rank) => Intern(new MDArrayType { Key = e.Key + "[" + new string(',', rank - 1) + "]", Elem = e, Rank = rank });
    public PtrType Ptr(TType e) => Intern(new PtrType { Key = e.Key + "*", Elem = e });
    public ByRefType ByRef(TType e) => Intern(new ByRefType { Key = e.Key + "&", Elem = e });
    public GenParamType GenParam(bool isMethod, int i) => Intern(new GenParamType { Key = (isMethod ? "!!" : "!") + i, IsMethod = isMethod, Index = i });

    public NamedType CorlibType(string full)
    {
        if (!byName.TryGetValue(full, out var d) || d.M != Corlib) throw new CompileError($"the corlib does not define {full}");
        return Inst(d, null);
    }

    public NamedType Prim(PrimitiveTypeCode c) => c switch
    {
        PrimitiveTypeCode.Boolean => CorlibType("System.Boolean"),
        PrimitiveTypeCode.Char => CorlibType("System.Char"),
        PrimitiveTypeCode.SByte => CorlibType("System.SByte"),
        PrimitiveTypeCode.Byte => CorlibType("System.Byte"),
        PrimitiveTypeCode.Int16 => CorlibType("System.Int16"),
        PrimitiveTypeCode.UInt16 => CorlibType("System.UInt16"),
        PrimitiveTypeCode.Int32 => CorlibType("System.Int32"),
        PrimitiveTypeCode.UInt32 => CorlibType("System.UInt32"),
        PrimitiveTypeCode.Int64 => CorlibType("System.Int64"),
        PrimitiveTypeCode.UInt64 => CorlibType("System.UInt64"),
        PrimitiveTypeCode.Single => CorlibType("System.Single"),
        PrimitiveTypeCode.Double => CorlibType("System.Double"),
        PrimitiveTypeCode.IntPtr => CorlibType("System.IntPtr"),
        PrimitiveTypeCode.UIntPtr => CorlibType("System.UIntPtr"),
        PrimitiveTypeCode.Object => CorlibType("System.Object"),
        PrimitiveTypeCode.String => CorlibType("System.String"),
        PrimitiveTypeCode.Void => CorlibType("System.Void"),
        _ => throw new CompileError($"primitive type {c} is not supported"),
    };

    public TType DecodeTypeHandle(Module m, EntityHandle h, GenCtx ctx)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeDefinition: return Inst(GetDef(m, (TypeDefinitionHandle)h), null);
            case HandleKind.TypeReference: return Inst(ResolveRef(m.MD, (TypeReferenceHandle)h), null);
            case HandleKind.TypeSpecification: return m.MD.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(Provider, ctx);
            default: throw new CompileError($"unexpected type token kind {h.Kind}");
        }
    }

    // ---- type queries ----

    public TypeDefInfo BaseDefOf(TypeDefInfo d)
    {
        if (baseDefCache.TryGetValue(d, out var b)) return b;
        var bh = d.Def.BaseType;
        if (bh.IsNil) b = null;
        else b = bh.Kind switch
        {
            HandleKind.TypeDefinition => GetDef(d.M, (TypeDefinitionHandle)bh),
            HandleKind.TypeReference => ResolveRef(d.M.MD, (TypeReferenceHandle)bh),
            _ => ((NamedType)DecodeTypeHandle(d.M, bh, GenCtx.Open)).Def,
        };
        baseDefCache[d] = b;
        return b;
    }
    bool IsCorlib(TypeDefInfo d, string full) => d != null && d.M == Corlib && d.FullName == full;
    public bool IsValueTypeDef(TypeDefInfo d)
    {
        var b = BaseDefOf(d);
        if (b == null) return false;
        if (IsCorlib(b, "System.Enum")) return true;
        return IsCorlib(b, "System.ValueType") && !IsCorlib(d, "System.Enum");
    }
    public bool IsEnumDef(TypeDefInfo d) => IsCorlib(BaseDefOf(d), "System.Enum");
    public bool IsValueType(TType t) => t is NamedType n && IsValueTypeDef(n.Def);
    public bool IsEnum(TType t) => t is NamedType n && IsEnumDef(n.Def);
    public bool IsRefType(TType t) => t is ArrayType || t is MDArrayType || (t is NamedType n && !IsValueTypeDef(n.Def) && !IsCorlib(n.Def, "System.Void"));
    public string PrimName(TType t) => t is NamedType n && n.Def.M == Corlib && n.Def.Namespace == "System" && n.Def.Enclosing == null && PrimNames.Contains(n.Def.Name) ? n.Def.Name : null;
    public TType EnumUnderlying(NamedType t) => FieldType(t, t.Def.Fields.First(f => !f.IsStatic));

    public TType FieldType(NamedType owner, FieldDefInfo f) => f.Def.DecodeSignature(Provider, new GenCtx(owner.Args, null));
    public List<(FieldDefInfo f, TType t)> InstanceFields(NamedType n) => n.Def.Fields.Where(f => !f.IsStatic).Select(f => (f, FieldType(n, f))).ToList();

    public NamedType BaseType(NamedType t)
    {
        var bh = t.Def.Def.BaseType;
        if (bh.IsNil) return null;
        return (NamedType)DecodeTypeHandle(t.Def.M, bh, new GenCtx(t.Args, null));
    }

    public List<NamedType> DirectInterfaces(NamedType t)
    {
        var md = t.Def.M.MD;
        return t.Def.Def.GetInterfaceImplementations()
            .Select(ih => (NamedType)DecodeTypeHandle(t.Def.M, md.GetInterfaceImplementation(ih).Interface, new GenCtx(t.Args, null)))
            .ToList();
    }

    // ---- methods and fields ----

    public static string SigKey(MethodSignature<TType> s) =>
        (s.Header.IsInstance ? "i" : "s") + s.GenericParameterCount + "|" + s.ReturnType.Key + "(" + string.Join(",", s.ParameterTypes.Select(p => p.Key)) + ")";

    public MethodInst Method(NamedType owner, MethodDefInfo d, TType[] margs)
    {
        margs ??= Array.Empty<TType>();
        var key = owner.Key + "::" + d.Name + "#" + d.Token.ToString("X8") + (margs.Length > 0 ? "<" + string.Join(",", margs.Select(a => a.Key)) + ">" : "");
        if (methodCache.TryGetValue(key, out var mi)) return mi;
        mi = new MethodInst { Owner = owner, Def = d, MArgs = margs, Key = key };
        mi.Sig = d.Def.DecodeSignature(Provider, new GenCtx(owner.Args, margs));
        methodCache[key] = mi;
        return mi;
    }

    NamedType DecodeParent(Module m, EntityHandle parent, GenCtx ctx)
    {
        if (parent.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
        {
            var t = DecodeTypeHandle(m, parent, ctx);
            if (t is NamedType n) return n;
            throw new CompileError($"members of {t} (multi-dimensional array or pointer type) are not supported");
        }
        throw new CompileError($"member reference parent of kind {parent.Kind} is not supported");
    }

    public (NamedType owner, MethodDefInfo def) FindMethod(NamedType owner, string name, string key)
    {
        for (var t = owner; t != null; t = BaseType(t))
            foreach (var md in t.Def.Methods)
                if (md.Name == name && md.OpenKey == key) return (t, md);
        throw new CompileError($"method {owner.Def.FullName}::{name} {key} not found (missing from the corlib?)");
    }

    public MethodInst ResolveMethod(Module m, EntityHandle h, GenCtx ctx)
    {
        switch (h.Kind)
        {
            case HandleKind.MethodDefinition:
                {
                    var md = GetMethodDef(m, (MethodDefinitionHandle)h);
                    TType[] targs = md.Owner.Arity > 0 ? ctx.T : null;
                    if (md.Owner.Arity > 0 && (targs == null || targs.Length != md.Owner.Arity))
                        throw new CompileError($"MethodDef token for generic type {md.Owner.FullName} outside its context");
                    return Method(Inst(md.Owner, targs), md, null);
                }
            case HandleKind.MemberReference:
                {
                    var mr = m.MD.GetMemberReference((MemberReferenceHandle)h);
                    if (mr.GetKind() != MemberReferenceKind.Method) throw new CompileError("field MemberRef used as method");
                    var parent = DecodeParent(m, mr.Parent, ctx);
                    var sig = mr.DecodeMethodSignature(Provider, GenCtx.Open);
                    var (declOwner, md) = FindMethod(parent, m.MD.GetString(mr.Name), SigKey(sig));
                    return Method(declOwner, md, null);
                }
            case HandleKind.MethodSpecification:
                {
                    var ms = m.MD.GetMethodSpecification((MethodSpecificationHandle)h);
                    var baseM = ResolveMethod(m, ms.Method, ctx);
                    var margs = ms.DecodeSignature(Provider, ctx).ToArray();
                    return Method(baseM.Owner, baseM.Def, margs);
                }
            default: throw new CompileError($"unexpected method token kind {h.Kind}");
        }
    }

    public FieldRef ResolveField(Module m, EntityHandle h, GenCtx ctx)
    {
        NamedType owner; FieldDefInfo fd;
        if (h.Kind == HandleKind.FieldDefinition)
        {
            fd = GetFieldDef(m, (FieldDefinitionHandle)h);
            owner = Inst(fd.Owner, fd.Owner.Arity > 0 ? ctx.T : null);
        }
        else if (h.Kind == HandleKind.MemberReference)
        {
            var mr = m.MD.GetMemberReference((MemberReferenceHandle)h);
            var parent = DecodeParent(m, mr.Parent, ctx);
            var name = m.MD.GetString(mr.Name);
            owner = null; fd = null;
            for (var t = parent; t != null && fd == null; t = BaseType(t))
            {
                fd = t.Def.Fields.FirstOrDefault(f => f.Name == name);
                owner = t;
            }
            if (fd == null) throw new CompileError($"field {parent.Def.FullName}::{name} not found");
        }
        else throw new CompileError($"unexpected field token kind {h.Kind}");
        return new FieldRef { Owner = owner, Def = fd, Type = FieldType(owner, fd) };
    }

    public string UserString(Module m, int token) => m.MD.GetUserString(MetadataTokens.UserStringHandle(token & 0x00FFFFFF));

    // ---- custom attributes / constants ----

    static string AttrTypeName(MetadataReader r, EntityHandle ctor)
    {
        EntityHandle parent;
        if (ctor.Kind == HandleKind.MethodDefinition) parent = r.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType();
        else if (ctor.Kind == HandleKind.MemberReference) parent = r.GetMemberReference((MemberReferenceHandle)ctor).Parent;
        else return null;
        if (parent.Kind == HandleKind.TypeDefinition) { var t = r.GetTypeDefinition((TypeDefinitionHandle)parent); return r.GetString(t.Namespace) + "." + r.GetString(t.Name); }
        if (parent.Kind == HandleKind.TypeReference) { var t = r.GetTypeReference((TypeReferenceHandle)parent); return r.GetString(t.Namespace) + "." + r.GetString(t.Name); }
        return null;
    }

    public bool HasAttribute(TypeDefInfo d, string attrFullName)
    {
        var r = d.M.MD;
        foreach (var cah in d.Def.GetCustomAttributes())
            if (AttrTypeName(r, r.GetCustomAttribute(cah).Constructor) == attrFullName) return true;
        return false;
    }

    public string FindRuntimeImport(MethodDefInfo md)
    {
        var r = md.Owner.M.MD;
        foreach (var cah in md.Def.GetCustomAttributes())
        {
            var ca = r.GetCustomAttribute(cah);
            if (AttrTypeName(r, ca.Constructor) != "Cil2C.Runtime.RuntimeImportAttribute") continue;
            var br = r.GetBlobReader(ca.Value);
            br.ReadUInt16(); // prolog 0x0001
            return br.ReadSerializedString();
        }
        return null;
    }

    /// <summary>Value of a literal (const) integral field, e.g. an enum member.</summary>
    public long ConstantValue(FieldDefInfo f)
    {
        var r = f.Owner.M.MD;
        var c = r.GetConstant(f.Def.GetDefaultValue());
        var br = r.GetBlobReader(c.Value); // blob is little-endian; BlobReader decodes it portably
        return c.TypeCode switch
        {
            ConstantTypeCode.Boolean => br.ReadBoolean() ? 1 : 0,
            ConstantTypeCode.Char => br.ReadChar(),
            ConstantTypeCode.SByte => br.ReadSByte(),
            ConstantTypeCode.Byte => br.ReadByte(),
            ConstantTypeCode.Int16 => br.ReadInt16(),
            ConstantTypeCode.UInt16 => br.ReadUInt16(),
            ConstantTypeCode.Int32 => br.ReadInt32(),
            ConstantTypeCode.UInt32 => br.ReadUInt32(),
            ConstantTypeCode.Int64 => br.ReadInt64(),
            ConstantTypeCode.UInt64 => (long)br.ReadUInt64(),
            _ => throw new CompileError($"constant of type {c.TypeCode} in {f}"),
        };
    }
}

/// <summary>Decodes ECMA-335 signature blobs into TType, substituting generic arguments from the context.</summary>
public sealed class SigProvider : ISignatureTypeProvider<TType, GenCtx>
{
    readonly TypeSystem ts;
    public SigProvider(TypeSystem ts) { this.ts = ts; }
    public TType GetArrayType(TType elementType, ArrayShape shape)
    {
        foreach (var lb in shape.LowerBounds) if (lb != 0) throw new CompileError("arrays with non-zero lower bounds are not supported");
        if (shape.Rank < 2) throw new CompileError("rank-1 general arrays (T[*]) are not supported");
        return ts.MDArray(elementType, shape.Rank);
    }
    public TType GetByReferenceType(TType elementType) => ts.ByRef(elementType);
    public TType GetFunctionPointerType(MethodSignature<TType> signature) => ts.Prim(PrimitiveTypeCode.IntPtr);
    public TType GetGenericInstantiation(TType genericType, ImmutableArray<TType> typeArguments) => ts.Inst(((NamedType)genericType).Def, typeArguments.ToArray());
    // a context without arguments for that position (open method/type) leaves !!n / !n in place
    public TType GetGenericMethodParameter(GenCtx c, int index) => c.M != null && index < c.M.Length ? c.M[index] : ts.GenParam(true, index);
    public TType GetGenericTypeParameter(GenCtx c, int index) => c.T != null && index < c.T.Length ? c.T[index] : ts.GenParam(false, index);
    public TType GetModifiedType(TType modifier, TType unmodifiedType, bool isRequired) => unmodifiedType;
    public TType GetPinnedType(TType elementType) => elementType;
    public TType GetPointerType(TType elementType) => ts.Ptr(elementType);
    public TType GetPrimitiveType(PrimitiveTypeCode typeCode) => ts.Prim(typeCode);
    public TType GetSZArrayType(TType elementType) => ts.SZArray(elementType);
    public TType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => ts.Inst(ts.GetDef(ts.ModuleOf(reader), handle), null);
    public TType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => ts.Inst(ts.ResolveRef(reader, handle), null);
    public TType GetTypeFromSpecification(MetadataReader reader, GenCtx c, TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, c);
}
