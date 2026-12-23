using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace Cil2C;

public sealed class VSlot { public MethodInst Decl; public MethodInst Impl; }

/// <summary>
/// Whole-program driver: reachability (worklist of methods), constructed types,
/// vtables / interface maps, naming, and C type mapping. Emission is in Emitter.cs,
/// method bodies in MethodCompiler.cs.
/// </summary>
public sealed partial class Compiler
{
    public readonly TypeSystem TS;
    public readonly NamedType TObject, TString, TArray, TValueType, TEnum, TVoid, TInt32, TInt64, TIntPtr, TSingle, TDouble;

    readonly Queue<MethodInst> pending = new();
    readonly HashSet<MethodInst> required = new();
    readonly List<MethodInst> methodOrder = new();
    readonly Dictionary<MethodInst, string> bodies = new();
    readonly HashSet<TType> mentioned = new();
    readonly List<TType> mentionedOrder = new();
    readonly HashSet<TType> tdNeeded = new();
    readonly List<TType> tdOrder = new();
    readonly HashSet<TType> constructed = new();
    readonly Dictionary<NamedType, List<VSlot>> vtables = new();
    readonly Dictionary<string, int> strIds = new();
    readonly List<string> strs = new();
    readonly List<(string ctype, string name, int count, string values)> rvaDecls = new();
    /// <summary>Several C files (one header, a data file, method files) instead of one: every
    /// symbol gets external linkage. Set before Run().</summary>
    public bool Split;
    public string Linkage => Split ? "" : "static ";
    /// <summary>Methods with a longer body than this (characters of C) are called once before the program
    /// starts and return at once: a browser compiles a function at its first call. -1: none. Set before Run().</summary>
    public int WarmUp = -1;
    public readonly List<MethodInst> Warmed = new();
    readonly Dictionary<string, FieldRef> statics = new();
    readonly List<string> staticOrder = new();
    readonly HashSet<NamedType> cctorTypes = new();
    readonly List<NamedType> cctorOrder = new();
    readonly HashSet<MethodInst> thunks = new();
    readonly List<MethodInst> thunkOrder = new();
    readonly Dictionary<MethodInst, string> names = new();
    readonly Dictionary<NamedType, List<string>> refPathCache = new();
    public MethodInst Entry;
    public readonly List<string> ExtraIncludes = new();
    string entryCctorCheck;
    MethodInst objectToString, typeInitEx;
    readonly List<(string kind, NamedType type, MethodInst ctor, MethodInst msgCtor)> exceptionGlue = new();
    bool emitting;

    static readonly (string kind, string type)[] ExceptionKinds =
    {
        ("CIL_EX_NULLREF", "System.NullReferenceException"), ("CIL_EX_INDEX", "System.IndexOutOfRangeException"),
        ("CIL_EX_INVALIDCAST", "System.InvalidCastException"), ("CIL_EX_OVERFLOW", "System.OverflowException"),
        ("CIL_EX_DIVZERO", "System.DivideByZeroException"), ("CIL_EX_ARRAYTYPEMISMATCH", "System.ArrayTypeMismatchException"),
        ("CIL_EX_ARITHMETIC", "System.ArithmeticException"), ("CIL_EX_OUTOFMEMORY", "System.OutOfMemoryException"),
        ("CIL_EX_NOTSUPPORTED", "System.NotSupportedException"), ("CIL_EX_ARGUMENTOUTOFRANGE", "System.ArgumentOutOfRangeException"),
        ("CIL_EX_ARGUMENT", "System.ArgumentException"), ("CIL_EX_INVALIDOPERATION", "System.InvalidOperationException"),
    };

    public Compiler(TypeSystem ts)
    {
        TS = ts;
        TObject = ts.CorlibType("System.Object");
        TString = ts.CorlibType("System.String");
        TArray = ts.CorlibType("System.Array");
        TValueType = ts.CorlibType("System.ValueType");
        TEnum = ts.CorlibType("System.Enum");
        TVoid = ts.CorlibType("System.Void");
        TInt32 = ts.CorlibType("System.Int32");
        TInt64 = ts.CorlibType("System.Int64");
        TIntPtr = ts.CorlibType("System.IntPtr");
        TSingle = ts.CorlibType("System.Single");
        TDouble = ts.CorlibType("System.Double");
    }

    public int MethodCount => bodies.Count;
    public int TypeCount => tdOrder.Count;

    // ------------------------------------------------------------------ driver

    public void Run()
    {
        var main = TS.Modules[0];
        int tok = main.PE.PEHeaders.CorHeader.EntryPointTokenOrRelativeVirtualAddress;
        if (tok == 0) throw new CompileError($"{main.Name} has no entry point");
        var h = MetadataTokens.EntityHandle(tok);
        if (h.Kind != HandleKind.MethodDefinition) throw new CompileError("native entry points are not supported");
        var md = TS.GetMethodDef(main, (MethodDefinitionHandle)h);
        Entry = TS.Method(TS.Inst(md.Owner, null), md, null);
        RequireMethod(Entry);
        entryCctorCheck = CctorCheck(Entry.Owner, null, false);

        // things the runtime needs regardless of the program
        Construct(TString);
        Construct(TS.SZArray(TString));
        foreach (var (kind, tn) in ExceptionKinds)
        {
            var t = TS.CorlibType(tn);
            Construct(t);
            var ctor = TS.Method(t, t.Def.Methods.First(m => m.Name == ".ctor" && m.OpenSig.ParameterTypes.Length == 0), null);
            RequireMethod(ctor);
            var mctor = TS.Method(t, t.Def.Methods.First(m => m.Name == ".ctor" && m.OpenSig.ParameterTypes.Length == 1 && m.OpenSig.ParameterTypes[0] == TString), null);
            RequireMethod(mctor);
            exceptionGlue.Add((kind, t, ctor, mctor));
        }
        {
            var tie = TS.CorlibType("System.TypeInitializationException");
            Construct(tie);
            typeInitEx = TS.Method(tie, tie.Def.Methods.First(m => m.Name == ".ctor" && m.OpenSig.ParameterTypes.Length == 2), null);
            RequireMethod(typeInitEx);
        }
        objectToString = TS.Method(TObject, TObject.Def.Methods.First(m => m.Name == "ToString" && m.OpenSig.ParameterTypes.Length == 0), null);
        Construct(TObject);
        Drain();
    }

    void Drain()
    {
        while (pending.Count > 0)
        {
            var m = pending.Dequeue();
            bodies[m] = new MethodCompiler(this, m).Compile();
        }
    }

    public string Describe(MethodInst m) => m.Owner.Def.FullName + (m.Owner.Args.Length > 0 ? "<" + string.Join(",", m.Owner.Args.Select(a => a.Key)) + ">" : "") + "::" + m.Def.Name;

    // ------------------------------------------------------------------ requirements

    void CheckNotEmitting(string what)
    {
        if (emitting) throw new CompileError("internal: new requirement during emission: " + what);
    }

    // ---- delegates: Invoke is synthesized (MethodCompiler.SynthesizeInvoke); .ctor is lowered
    // at newobj; BeginInvoke/EndInvoke are never callable (their vtable slots throw).
    public bool IsDelegate(NamedType t)
    {
        var b = TS.BaseType(t);
        return b != null && b.Def.M == TS.Corlib && b.Def.FullName == "System.MulticastDelegate";
    }
    public bool IsDelegateInvoke(MethodInst m) => !m.Def.HasBody && m.Def.Name == "Invoke" && IsDelegate(m.Owner);
    public bool IsRuntimeStub(MethodInst m) => !m.Def.HasBody && m.Def.RuntimeImport == null && m.Def.Name != "Invoke" && IsDelegate(m.Owner);
    NamedType tDelegate;
    public NamedType TDelegate => tDelegate ??= TS.CorlibType("System.Delegate");
    /// <summary>C member name of a System.Delegate field (_target, _methodPtr, _invocationList, _invocationCount).</summary>
    public string DelegateField(string name)
    {
        var f = TDelegate.Def.Fields.FirstOrDefault(x => x.Name == name && !x.IsStatic) ?? throw new CompileError("the corlib's System.Delegate has no field " + name);
        return FieldName(f);
    }

    /// <summary>C expression for the address of a method's code as stored in a delegate (ldftn).</summary>
    public string FnPtrFor(MethodInst m)
    {
        if (m.Def.RuntimeImport != null) return m.Def.RuntimeImport;
        if (IsRuntimeStub(m)) throw new CompileError($"ldftn of runtime method {Describe(m)}");
        RequireMethod(m);
        if (m.Sig.Header.IsInstance && TS.IsValueType(m.Owner))
        {
            // the delegate's target is the boxed value: go through the unboxing thunk
            RequireTD(m.Owner);
            if (thunks.Add(m)) { CheckNotEmitting(m.Key); thunkOrder.Add(m); }
            return "ub_" + MethodName(m).Substring(2);
        }
        return MethodName(m);
    }

    public void RequireMethod(MethodInst m)
    {
        if (m.Def.RuntimeImport != null) return;
        if (required.Contains(m)) return;
        if (IsRuntimeStub(m)) return;
        if (!m.Def.HasBody && !IsDelegateInvoke(m))
        {
            if (m.Def.IsAbstract) throw new CompileError($"call to abstract method {Describe(m)}");
            throw new CompileError($"{Describe(m)} has no IL body and no [RuntimeImport]");
        }
        if (m.Def.Arity > 0 && m.MArgs.Length != m.Def.Arity) throw new CompileError($"open generic method {Describe(m)}");
        CheckNotEmitting(m.Key);
        required.Add(m);
        methodOrder.Add(m);
        pending.Enqueue(m);
    }

    public void Mention(TType t)
    {
        if (t is NamedType n && NeedsStruct(n) && mentioned.Add(n)) { CheckNotEmitting(t.Key); mentionedOrder.Add(n); }
    }

    public void RequireTD(TType t)
    {
        if (t is GenParamType || t is ByRefType || t is PtrType) throw new CompileError("no type descriptor for " + t);
        if (tdNeeded.Add(t)) { CheckNotEmitting(t.Key); tdOrder.Add(t); }
        if (t is NamedType n) Mention(n);
    }

    /// <summary>The type can have instances: give it a full vtable and interface map.</summary>
    public void Construct(TType t)
    {
        RequireTD(t);
        if (!constructed.Add(t)) return;
        CheckNotEmitting(t.Key);
        if (t is ArrayType a) { RequireTD(a.Elem); Construct(TArray); return; }
        if (t is MDArrayType ma) { RequireTD(ma.Elem); Construct(TArray); return; }
        var n = (NamedType)t;
        if (n.Def.IsInterface) return;
        for (var b = TS.BaseType(n); b != null; b = TS.BaseType(b)) RequireTD(b);
        foreach (var s in GetVTable(n)) RequireImpl(s.Impl);
        foreach (var itf in AllInterfaces(n))
        {
            RequireTD(itf);
            foreach (var im in InterfaceMethods(itf)) RequireImpl(FindItfImpl(n, itf, im));
        }
    }

    void RequireImpl(MethodInst impl)
    {
        if (impl.Def.IsAbstract) return;
        RequireMethod(impl);
        if (TS.IsValueType(impl.Owner) && impl.Def.RuntimeImport == null && thunks.Add(impl)) thunkOrder.Add(impl);
    }

    public bool IsConstructed(TType t) => constructed.Contains(t);

    /// <summary>C statement that runs the type initializer if needed, or null.</summary>
    public string CctorCheck(NamedType t, MethodInst cur, bool isFieldAccess)
    {
        var cc = t.Def.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.IsStatic);
        if (cc == null) return null;
        if (cur != null && cur.Owner == t && cur.Def == cc) return null;
        if (!isFieldAccess)
        {
            // precise (non-beforefieldinit) semantics: static method calls and instance
            // creation trigger the initializer; calls from inside the type do not need to.
            if (t.Def.BeforeFieldInit) return null;
            if (cur != null && cur.Owner == t) return null;
        }
        RequireMethod(TS.Method(t, cc, null));
        if (cctorTypes.Add(t)) { CheckNotEmitting(t.Key); cctorOrder.Add(t); }
        var mt = Mangle.Type(t);
        return $"if (!cc_{mt}) ccr_{mt}();";
    }

    public string StaticField(FieldRef f)
    {
        string name = "sf_" + Mangle.Type(f.Owner) + "_H" + Mangle.Id(f.Def.Name);
        if (!statics.ContainsKey(name))
        {
            CheckNotEmitting(name);
            if (f.Def.HasRva) throw new CompileError($"static field with RVA data {f.Def} is only supported through RuntimeHelpers.InitializeArray");
            statics[name] = f;
            staticOrder.Add(name);
            CType(f.Type);
            if (KindOf(f.Type) == SK.VT && RefPaths((NamedType)f.Type).Count > 0) RequireTD(f.Type);
        }
        return name;
    }

    public int StrLit(string s)
    {
        if (!strIds.TryGetValue(s, out int id)) { id = strs.Count; strs.Add(s); strIds[s] = id; }
        return id;
    }

    // ------------------------------------------------------------------ vtables & interfaces

    public List<VSlot> GetVTable(NamedType t)
    {
        if (vtables.TryGetValue(t, out var vt)) return vt;
        vt = new List<VSlot>();
        if (t.Def.IsInterface) { vtables[t] = vt; return vt; }
        var bt = TS.BaseType(t);
        if (bt != null) foreach (var s in GetVTable(bt)) vt.Add(new VSlot { Decl = s.Decl, Impl = s.Impl });
        foreach (var md in t.Def.Methods)
        {
            if (!md.IsVirtual || md.IsStatic || md.Arity > 0) continue;
            var mi = TS.Method(t, md, null);
            int idx = -1;
            if (!md.IsNewSlot)
            {
                string key = TypeSystem.SigKey(mi.Sig);
                for (int i = vt.Count - 1; i >= 0; i--)
                    if (vt[i].Decl.Def.Name == md.Name && TypeSystem.SigKey(vt[i].Decl.Sig) == key) { idx = i; break; }
            }
            if (idx >= 0) vt[idx].Impl = mi;
            else vt.Add(new VSlot { Decl = mi, Impl = mi });
        }
        // explicit overrides of class methods (MethodImpl table)
        var r = t.Def.M.MD;
        foreach (var mih in t.Def.Def.GetMethodImplementations())
        {
            var mimpl = r.GetMethodImplementation(mih);
            var decl = TS.ResolveMethod(t.Def.M, mimpl.MethodDeclaration, new GenCtx(t.Args, null));
            if (decl.Owner.Def.IsInterface) continue;
            var body = TS.ResolveMethod(t.Def.M, mimpl.MethodBody, new GenCtx(t.Args, null));
            foreach (var s in vt) if (s.Decl == decl || s.Impl == decl) s.Impl = body;
        }
        vtables[t] = vt;
        return vt;
    }

    public int SlotOf(MethodInst m)
    {
        var vt = GetVTable(m.Owner);
        for (int i = 0; i < vt.Count; i++) if (vt[i].Decl == m || vt[i].Impl == m) return i;
        throw new CompileError($"no vtable slot for {Describe(m)}");
    }

    public List<NamedType> AllInterfaces(NamedType t)
    {
        var res = new List<NamedType>();
        void Add(NamedType i)
        {
            if (res.Contains(i)) return;
            res.Add(i);
            foreach (var j in TS.DirectInterfaces(i)) Add(j);
        }
        for (var c = t; c != null; c = TS.BaseType(c)) foreach (var i in TS.DirectInterfaces(c)) Add(i);
        return res;
    }

    // ---- generic interfaces of T[] (implemented by System.SZArrayHelper<T> in the corlib).
    // An array type gets an interface map only if the program uses one of the generic
    // interfaces with its element type (checked to a fixpoint in Closure()).
    readonly HashSet<ArrayType> arrayItfEnabled = new();
    static readonly string[] ArrayItfNames = { "System.Collections.Generic.IList`1", "System.Collections.Generic.ICollection`1", "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.IEnumerable" };

    public List<NamedType> ArrayInterfaces(ArrayType a) =>
        ArrayItfNames.Select(n => { var d = TS.CorlibType(n).Def; return d.Arity == 1 ? TS.Inst(d, new[] { a.Elem }) : TS.Inst(d, null); }).ToList();

    public bool ArrayHasInterfaces(ArrayType a) => arrayItfEnabled.Contains(a);

    public MethodInst ArrayItfImpl(ArrayType a, NamedType itf, MethodInst im)
    {
        var helper = TS.Inst(TS.CorlibType("System.SZArrayHelper`1").Def, new[] { a.Elem });
        string name = itf.Def.Name.Replace("`1", "T") + "_" + im.Def.Name;
        var md = helper.Def.Methods.FirstOrDefault(m => m.Name == name && m.IsStatic)
            ?? throw new CompileError("the corlib SZArrayHelper<T> has no " + name);
        return TS.Method(helper, md, null);
    }

    bool EnableArrayInterfaces()
    {
        bool changed = false;
        foreach (var t in tdOrder.ToList())
        {
            if (t is not ArrayType a || !constructed.Contains(a) || arrayItfEnabled.Contains(a)) continue;
            var itfs = ArrayInterfaces(a);
            if (!itfs.Take(5).Any(i => tdNeeded.Contains(i))) continue;
            arrayItfEnabled.Add(a);
            changed = true;
            foreach (var itf in itfs)
            {
                RequireTD(itf);
                foreach (var im in InterfaceMethods(itf)) RequireMethod(ArrayItfImpl(a, itf, im));
            }
        }
        return changed;
    }

    public List<MethodInst> InterfaceMethods(NamedType itf) =>
        itf.Def.Methods.Where(m => !m.IsStatic && m.IsVirtual).Select(m => TS.Method(itf, m, null)).ToList();

    public int ItfIndex(MethodInst im)
    {
        int i = InterfaceMethods(im.Owner).IndexOf(im);
        if (i < 0) throw new CompileError($"{Describe(im)} is not an interface method");
        return i;
    }

    /// <summary>
    /// Implementation of interface method im for class/struct t (ECMA-335 II.12.2):
    /// explicit MethodImpl entries first, then a virtual method with the same name and
    /// signature, searching from the most derived type that declares the interface;
    /// finally a default interface method body. Virtual implementations are mapped
    /// through t's vtable so that overrides in derived classes win.
    /// </summary>
    public MethodInst FindItfImpl(NamedType t, NamedType itf, MethodInst im)
    {
        for (var l = t; l != null; l = TS.BaseType(l))
        {
            var r = l.Def.M.MD;
            foreach (var mih in l.Def.Def.GetMethodImplementations())
            {
                var mimpl = r.GetMethodImplementation(mih);
                var decl = TS.ResolveMethod(l.Def.M, mimpl.MethodDeclaration, new GenCtx(l.Args, null));
                if (decl == im) return MapThroughVTable(t, TS.ResolveMethod(l.Def.M, mimpl.MethodBody, new GenCtx(l.Args, null)));
            }
        }
        NamedType start = t;
        for (var l = t; l != null; l = TS.BaseType(l)) if (TS.DirectInterfaces(l).Contains(itf)) { start = l; break; }
        string key = TypeSystem.SigKey(im.Sig);
        for (var l = start; l != null; l = TS.BaseType(l))
            foreach (var md in l.Def.Methods)
            {
                if (md.Name != im.Def.Name || md.IsStatic || !md.IsVirtual || md.Arity != im.Def.Arity) continue;
                var cand = TS.Method(l, md, null);
                if (TypeSystem.SigKey(cand.Sig) == key) return MapThroughVTable(t, cand);
            }
        if (!im.Def.IsAbstract && im.Def.HasBody) return im;
        throw new CompileError($"{t.Def.FullName} does not implement {Describe(im)}");
    }

    MethodInst MapThroughVTable(NamedType t, MethodInst impl)
    {
        if (!impl.Def.IsVirtual) return impl;
        var own = GetVTable(impl.Owner);
        for (int i = 0; i < own.Count; i++)
            if (own[i].Decl == impl || own[i].Impl == impl) return GetVTable(t)[i].Impl;
        return impl;
    }

    /// <summary>For `constrained. T callvirt m` with value type T: the method that implements m on T.</summary>
    public MethodInst ResolveConstrained(NamedType t, MethodInst m)
    {
        if (m.Owner.Def.IsInterface) return FindItfImpl(t, m.Owner, m);
        if (!m.Def.IsVirtual) return m;
        return GetVTable(t)[SlotOf(m)].Impl;
    }

    // ------------------------------------------------------------------ names and C types

    public string MethodName(MethodInst m)
    {
        if (!names.TryGetValue(m, out var n)) { n = Mangle.Method(m); names[m] = n; }
        return n;
    }

    /// <summary>Function to call directly: a [RuntimeImport] symbol or a compiled method.</summary>
    public string Callee(MethodInst m)
    {
        if (m.Def.RuntimeImport != null) return m.Def.RuntimeImport;
        if (IsRuntimeStub(m)) throw new CompileError($"{Describe(m)} (delegate BeginInvoke/EndInvoke or a direct .ctor call) is not supported");
        RequireMethod(m);
        return MethodName(m);
    }

    public string FieldName(FieldDefInfo f) => "f_" + Mangle.Id(f.Name);
    public string TD(TType t) { RequireTD(t); return "td_" + Mangle.Type(t); }
    public string BoxName(TType t) => "bx_" + Mangle.Type(t);

    public bool IsSpecial(NamedType n) => n == TObject || n == TString || n == TArray;
    public bool NeedsStruct(NamedType n) => !IsSpecial(n) && n != TVoid && TS.PrimName(n) == null && !TS.IsEnum(n) && !n.Def.IsInterface;

    public string StructName(NamedType n)
    {
        if (n == TObject) return "cil_object";
        if (n == TString) return "cil_string";
        if (n == TArray) return "cil_array";
        Mention(n);
        return "ct_" + Mangle.Type(n);
    }

    public static string PrimC(string p) => p switch
    {
        "Boolean" => "uint8_t", "Char" => "uint16_t", "SByte" => "int8_t", "Byte" => "uint8_t",
        "Int16" => "int16_t", "UInt16" => "uint16_t", "Int32" => "int32_t", "UInt32" => "uint32_t",
        "Int64" => "int64_t", "UInt64" => "uint64_t", "Single" => "float", "Double" => "double",
        "IntPtr" => "intptr_t", "UIntPtr" => "uintptr_t", _ => throw new CompileError("not a primitive: " + p),
    };

    /// <summary>C storage type of a CIL type (locals, fields, parameters, array elements).</summary>
    public string CType(TType t)
    {
        switch (t)
        {
            case ByRefType r: return PtrTo(r.Elem);
            case PtrType p: return PtrTo(p.Elem);
            case ArrayType: return "cil_array*";
            case MDArrayType: return "cil_array*";
            case NamedType n:
                if (n == TVoid) return "void";
                var pn = TS.PrimName(n);
                if (pn != null) return PrimC(pn);
                if (TS.IsEnum(n)) return CType(TS.EnumUnderlying(n));
                if (TS.IsValueType(n)) return StructName(n);
                if (n == TObject || n.Def.IsInterface) return "cil_object*";
                if (n == TString) return "cil_string*";
                if (n == TArray) return "cil_array*";
                return StructName(n) + "*";
        }
        throw new CompileError("no C type for " + t);
    }
    string PtrTo(TType e) => e == TVoid ? "void*" : CType(e) + "*";

    /// <summary>Evaluation stack kind of a CIL type (ECMA-335 III.1.1).</summary>
    public SK KindOf(TType t)
    {
        switch (t)
        {
            case ByRefType: case PtrType: return SK.Ref;
            case ArrayType: case MDArrayType: return SK.O;
            case NamedType n:
                var p = TS.PrimName(n);
                if (p != null) return p switch { "Int64" or "UInt64" => SK.I8, "IntPtr" or "UIntPtr" => SK.I, "Single" => SK.F4, "Double" => SK.F8, _ => SK.I4 };
                if (TS.IsEnum(n)) return KindOf(TS.EnumUnderlying(n));
                if (TS.IsValueType(n)) return SK.VT;
                return SK.O;
        }
        throw new CompileError("no stack kind for " + t);
    }

    public string ThisCType(MethodInst m) => TS.IsValueType(m.Owner) ? CType(TS.ByRef(m.Owner)) : CType(m.Owner);

    public string Zero(TType t) => KindOf(t) == SK.VT ? $"({CType(t)}){{0}}" : "0";

    public string Prototype(MethodInst m, bool volatileParams, string nameOverride = null)
    {
        var ps = new List<string>();
        string q = volatileParams ? " volatile" : "";
        int i = 0;
        if (m.Sig.Header.IsInstance) ps.Add($"{ThisCType(m)}{q} a{i++}");
        foreach (var p in m.Sig.ParameterTypes) ps.Add($"{CType(p)}{q} a{i++}");
        return $"{Linkage}{CType(m.Sig.ReturnType)} {nameOverride ?? MethodName(m)}({(ps.Count == 0 ? "void" : string.Join(", ", ps))})";
    }

    /// <summary>Reference-field paths (C member designators) inside an instance of n, for offsetof().</summary>
    public List<string> RefPaths(NamedType n)
    {
        if (refPathCache.TryGetValue(n, out var res)) return res;
        res = new List<string>();
        if (NeedsStruct(n))
        {
            if (!TS.IsValueType(n))
            {
                var b = TS.BaseType(n);
                if (b != null && NeedsStruct(b)) foreach (var p in RefPaths(b)) res.Add("base." + p);
            }
            foreach (var (f, ft) in TS.InstanceFields(n))
            {
                if (TS.IsRefType(ft)) res.Add(FieldName(f));
                else if (ft is NamedType fn && KindOf(fn) == SK.VT)
                    foreach (var p in RefPaths(fn)) res.Add(FieldName(f) + "." + p);
            }
        }
        refPathCache[n] = res;
        return res;
    }

    readonly Dictionary<NamedType, List<string>> refOffCache = new();

    /// <summary>
    /// The same reference fields as RefPaths, as C constant expressions for their byte offsets,
    /// built from single-level offsetof() terms. MSVC (C mode) evaluates offsetof(T, a.b) with a
    /// nested member designator to 0 in static initializers, which silently broke the GC maps of
    /// derived classes and of structs embedded in other types.
    /// </summary>
    public List<string> RefOffsets(NamedType n)
    {
        if (refOffCache.TryGetValue(n, out var res)) return res;
        res = new List<string>();
        if (NeedsStruct(n))
        {
            string sn = "ct_" + Mangle.Type(n);
            if (!TS.IsValueType(n))
            {
                var b = TS.BaseType(n);
                if (b != null && NeedsStruct(b)) foreach (var p in RefOffsets(b)) res.Add($"offsetof({sn}, base) + {p}");
            }
            foreach (var (f, ft) in TS.InstanceFields(n))
            {
                if (TS.IsRefType(ft)) res.Add($"offsetof({sn}, {FieldName(f)})");
                else if (ft is NamedType fn && KindOf(fn) == SK.VT)
                    foreach (var p in RefOffsets(fn)) res.Add($"offsetof({sn}, {FieldName(f)}) + {p}");
            }
        }
        refOffCache[n] = res;
        return res;
    }

    /// <summary>Size in bytes of the data behind an RVA field (its type has a ClassLayout or is primitive).</summary>
    public int FieldDataSize(FieldDefInfo f)
    {
        var t = f.Def.DecodeSignature(TS.Provider, GenCtx.Open);
        var pn = TS.PrimName(t);
        if (pn != null) return pn switch { "Boolean" or "SByte" or "Byte" => 1, "Char" or "Int16" or "UInt16" => 2, "Int32" or "UInt32" or "Single" => 4, _ => 8 };
        if (t is NamedType n)
        {
            var layout = n.Def.Def.GetLayout();
            if (layout.Size > 0) return layout.Size;
        }
        throw new CompileError($"cannot determine the data size of {f}");
    }

    /// <summary>
    /// Emits a static C array with the RVA data decoded element by element from its
    /// little-endian file representation, so the initializer is correct on big-endian targets.
    /// </summary>
    public string AddRvaData(TType elem, ImmutableArray<byte> bytes)
    {
        var pn = TS.PrimName(elem);
        if (pn == null && TS.IsEnum(elem)) pn = TS.PrimName(TS.EnumUnderlying((NamedType)elem));
        if (pn == null) throw new CompileError($"RuntimeHelpers.InitializeArray for element type {elem}");
        int es = pn switch { "Boolean" or "SByte" or "Byte" => 1, "Char" or "Int16" or "UInt16" => 2, "Int32" or "UInt32" or "Single" => 4, _ => 8 };
        if (bytes.Length % es != 0) throw new CompileError("RVA data size is not a multiple of the element size");
        var span = bytes.AsSpan();
        var vals = new List<string>();
        for (int i = 0; i < bytes.Length; i += es)
        {
            var s = span.Slice(i, es);
            vals.Add(pn switch
            {
                "Boolean" or "Byte" => s[0].ToString(),
                "SByte" => ((sbyte)s[0]).ToString(),
                "Char" or "UInt16" => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s).ToString(),
                "Int16" => System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(s).ToString(),
                "Int32" => MethodCompiler.I4Lit(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(s)),
                "UInt32" => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s) + "u",
                "Int64" => MethodCompiler.I8Lit(System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(s)),
                "UInt64" => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(s) + "ull",
                "Single" => MethodCompiler.FloatConst(BitConverter.Int32BitsToSingle(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(s))),
                "Double" => MethodCompiler.DoubleConst(BitConverter.Int64BitsToDouble(System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(s))),
                _ => throw new CompileError("RVA element " + pn),
            });
        }
        string name = "rva_" + rvaDecls.Count;
        rvaDecls.Add((PrimC(pn), name, vals.Count, string.Join(", ", vals)));
        return name;
    }
}
