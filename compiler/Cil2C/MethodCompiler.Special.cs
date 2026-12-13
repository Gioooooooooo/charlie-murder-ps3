using System.Text;

namespace Cil2C;

// Methods whose C body cil2c writes itself (delegate Invoke, intrinsics), delegate
// construction and ldftn/ldvirtftn, and Nullable<T> boxing rules (ECMA-335 III.4.1, III.4.33).
public sealed partial class MethodCompiler
{
    /// <summary>A C body for M that does not come from IL, or null.</summary>
    string SpecialBody()
    {
        if (C.IsDelegateInvoke(M)) return SynthesizeInvoke();
        var owner = M.Owner.Def;
        if (owner.M == TS.Corlib && owner.FullName == "System.Collections.Generic.EqualityComparer`1" && M.Def.Name == "Create")
            return EqualityComparerCreate();
        if (owner.M == TS.Corlib && owner.FullName == "System.Activator" && M.Def.Name == "CreateInstance" && M.MArgs.Length == 1)
            return ActivatorCreateInstance(M.MArgs[0]);
        return null;
    }

    /// <summary>Activator.CreateInstance&lt;T&gt;() (C# `new T()`), resolved per instantiation.</summary>
    string ActivatorCreateInstance(TType t)
    {
        var o = new StringBuilder();
        o.Append("/* ").Append(Comment(C.Describe(M))).Append(" (intrinsic) */\n");
        o.Append(C.Prototype(M, false)).Append("\n{\n");
        string rt = C.CType(M.Sig.ReturnType);
        if (TS.IsValueType(t))
            o.Append($"    {rt} r; memset(&r, 0, sizeof(r)); return r;\n}}\n");
        else
        {
            var n = t as NamedType ?? throw new CompileError("Activator.CreateInstance of " + t);
            var ctor = n.Def.Methods.FirstOrDefault(m => m.Name == ".ctor" && !m.IsStatic && m.OpenSig.ParameterTypes.Length == 0)
                ?? throw new CompileError($"{n.Def.FullName} has no parameterless constructor (new T())");
            var mi = TS.Method(n, ctor, null);
            C.Construct(n);
            var chk = C.CctorCheck(n, M, false);
            if (chk != null) o.Append("    ").Append(chk).Append('\n');
            o.Append($"    void* nt = cil_gc_alloc(&{C.TD(n)}, sizeof({C.StructName(n)}));\n    {C.Callee(mi)}(nt);\n    return ({rt})nt;\n}}\n");
        }
        return o.ToString();
    }

    /// <summary>
    /// D::Invoke(args): a multicast delegate calls every element of its invocation list and
    /// returns the last result; a single delegate calls its function pointer, passing the
    /// target first when there is one (instance method or closed static method).
    /// </summary>
    string SynthesizeInvoke()
    {
        var o = new StringBuilder();
        o.Append("/* ").Append(Comment(C.Describe(M))).Append(" (synthesized) */\n");
        o.Append(C.Prototype(M, false)).Append("\n{\n");
        string ds = C.StructName(C.TDelegate);
        string fT = C.DelegateField("_target"), fP = C.DelegateField("_methodPtr"), fL = C.DelegateField("_invocationList"), fN = C.DelegateField("_invocationCount");
        var ps = M.Sig.ParameterTypes;
        bool isVoid = M.Sig.ReturnType == C.TVoid;
        string rt = C.CType(M.Sig.ReturnType);
        string args = string.Concat(ps.Select((p, i) => $", a{i + 1}"));
        string argList = string.Join(", ", ps.Select((p, i) => $"a{i + 1}"));
        string ptypes = string.Concat(ps.Select(p => ", " + C.CType(p)));
        string ptypesStatic = ps.Length == 0 ? "void" : string.Join(", ", ps.Select(p => C.CType(p)));
        string ret = isVoid ? "" : "return ";
        o.Append($"    {ds}* d = ({ds}*)cil_nullchk(a0);\n");
        o.Append($"    if (d->{fL}) {{\n");
        o.Append($"        int32_t i, n = d->{fN};\n");
        if (!isVoid) o.Append($"        {rt} r; memset(&r, 0, sizeof(r));\n");
        o.Append($"        for (i = 0; i < n; i++) {(isVoid ? "" : "r = ")}{C.MethodName(M)}(({C.CType(M.Owner)})((void**)CIL_ARRAY_DATA(d->{fL}))[i]{args});\n");
        o.Append(isVoid ? "        return;\n" : "        return r;\n");
        o.Append("    }\n");
        o.Append($"    if (d->{fT}) {ret}(({rt} (*)(void*{ptypes}))d->{fP})(d->{fT}{args});\n");
        o.Append($"    else {ret}(({rt} (*)({ptypesStatic}))d->{fP})({argList});\n");
        o.Append("}\n");
        return o.ToString();
    }

    /// <summary>
    /// EqualityComparer&lt;T&gt;.Create(): what .NET picks by reflection, decided at compile time.
    /// T implementing IEquatable&lt;T&gt; gets GenericEqualityComparer&lt;T&gt; (no boxing).
    /// </summary>
    string EqualityComparerCreate()
    {
        var t = M.Owner.Args[0];
        NamedType impl = null;
        if (t is NamedType tn && !(tn.Def.FullName == "System.Nullable`1"))
        {
            var iequ = TS.CorlibType("System.IEquatable`1").Def;
            bool equatable = C.AllInterfaces(tn).Any(i => i.Def == iequ && i.Args.Length == 1 && i.Args[0] == t);
            if (equatable)
            {
                var g = TS.CorlibType("System.Collections.Generic.GenericEqualityComparer`1").Def;
                impl = TS.Inst(g, new[] { t });
            }
        }
        if (impl == null) impl = TS.Inst(TS.CorlibType("System.Collections.Generic.ObjectEqualityComparer`1").Def, new[] { t });
        C.Construct(impl);
        var ctor = TS.Method(impl, impl.Def.Methods.First(m => m.Name == ".ctor" && m.OpenSig.ParameterTypes.Length == 0), null);
        var o = new StringBuilder();
        o.Append("/* ").Append(Comment(C.Describe(M))).Append(" (intrinsic: ").Append(Comment(C.ClrName(impl))).Append(") */\n");
        o.Append(C.Prototype(M, false)).Append("\n{\n");
        o.Append($"    void* nt = cil_gc_alloc(&{C.TD(impl)}, sizeof({C.StructName(impl)}));\n");
        o.Append($"    {C.Callee(ctor)}(nt);\n");
        o.Append($"    return ({C.CType(M.Sig.ReturnType)})nt;\n}}\n");
        return o.ToString();
    }

    /// <summary>newobj D::.ctor(object target, native int method)</summary>
    void NewDelegate(NamedType t)
    {
        var a = PopN(2);
        C.Construct(t);
        string ds = C.StructName(C.TDelegate);
        E($"{{ void* nt = cil_gc_alloc(&{C.TD(t)}, sizeof({C.StructName(t)})); (({ds}*)nt)->{C.DelegateField("_target")} = {a[0].N}; (({ds}*)nt)->{C.DelegateField("_methodPtr")} = (intptr_t){a[1].N};");
        var r = Push(SK.O, t);
        E($"  {r.N} = nt; }}");
    }

    void LdFtn(MethodInst m)
    {
        if (!m.Sig.Header.IsInstance)
        {
            var chk = C.CctorCheck(m.Owner, M, false);
            if (chk != null) E(chk);   // the call through the delegate skips the caller-side check
        }
        PushE(SK.I, C.TIntPtr, $"(intptr_t){C.FnPtrFor(m)}");
    }

    void LdVirtFtn(MethodInst m)
    {
        var o = Pop();
        if (m.Owner.Def.IsInterface)
        {
            C.RequireTD(m.Owner);
            PushE(SK.I, C.TIntPtr, $"(intptr_t)cil_itf_lookup({o.N}, &{C.TD(m.Owner)})[{C.ItfIndex(m)}]");
        }
        else if (m.Def.IsVirtual && !m.Def.IsFinal && !m.Owner.Def.IsSealed)
            PushE(SK.I, C.TIntPtr, $"(intptr_t)CIL_VSLOT({o.N}, {C.SlotOf(m)})");
        else
        {
            E($"cil_nullchk({o.N});");
            PushE(SK.I, C.TIntPtr, $"(intptr_t){C.FnPtrFor(m)}");
        }
    }

    // ---- multi-dimensional arrays: the runtime-provided .ctor/Get/Set/Address of T[,]

    bool MdArrayOp(Instr ins)
    {
        var h = Tok(ins);
        if (h.Kind != System.Reflection.Metadata.HandleKind.MemberReference) return false;
        var mr = Mod.MD.GetMemberReference((System.Reflection.Metadata.MemberReferenceHandle)h);
        if (mr.Parent.Kind != System.Reflection.Metadata.HandleKind.TypeSpecification) return false;
        if (TS.DecodeTypeHandle(Mod, mr.Parent, ctx) is not MDArrayType md) return false;
        string name = Mod.MD.GetString(mr.Name);
        int r = md.Rank;
        int nparams = mr.DecodeMethodSignature(TS.Provider, ctx).ParameterTypes.Length;
        string Idx(SV[] a) => "(const int32_t[]){ " + string.Join(", ", a.Select(x => $"(int32_t){x.N}")) + " }";
        string ct = C.CType(md.Elem);
        switch (name)
        {
            case ".ctor":
                {
                    if (nparams != r) throw new CompileError("multi-dimensional array constructor with lower bounds is not supported");
                    var a = PopN(r);
                    C.Construct(md);
                    PushE(SK.O, md, $"cil_new_mdarray(&{C.TD(md)}, {r}, {Idx(a)})");
                    return true;
                }
            case "Get":
                {
                    var a = PopN(r); var arr = Pop();
                    PushE(C.KindOf(md.Elem), md.Elem, LoadExpr($"*({ct}*)cil_md_elem_addr({arr.N}, {r}, {Idx(a)})", md.Elem));
                    return true;
                }
            case "Set":
                {
                    var v = Pop(); var a = PopN(r); var arr = Pop();
                    if (C.KindOf(md.Elem) == SK.O) E($"cil_md_stelem_ref({arr.N}, {r}, {Idx(a)}, {v.N});");
                    else E($"*({ct}*)cil_md_elem_addr({arr.N}, {r}, {Idx(a)}) = {StoreExpr(v, md.Elem)};");
                    return true;
                }
            case "Address":
                {
                    var a = PopN(r); var arr = Pop();
                    PushE(SK.Ref, TS.ByRef(md.Elem), $"cil_md_elem_addr({arr.N}, {r}, {Idx(a)})");
                    return true;
                }
        }
        throw new CompileError($"multi-dimensional array method {name} is not supported");
    }

    // ---- Nullable<T>

    static bool IsNullable(TType t) => t is NamedType n && n.Def.FullName == "System.Nullable`1" && n.Args.Length == 1;
    string NField(NamedType n, string name) => C.FieldName(n.Def.Fields.First(f => f.Name == name && !f.IsStatic));

    /// <summary>box Nullable&lt;T&gt;: null when empty, otherwise a boxed T.</summary>
    void BoxNullable(NamedType n, SV v)
    {
        var inner = n.Args[0];
        C.Construct(inner);
        temps["cbx"] = "void*";
        string bx = C.BoxName(inner);
        E($"if ({v.N}.{NField(n, "hasValue")}) {{ cbx = cil_gc_alloc(&{C.TD(inner)}, sizeof({bx})); (({bx}*)cbx)->v = {v.N}.{NField(n, "value")}; }} else cbx = NULL;");
        PushE(SK.O, inner, "cbx");
    }

    /// <summary>unbox.any Nullable&lt;T&gt;: null gives an empty value, a boxed T gives a full one.</summary>
    void UnboxNullable(NamedType n, SV o)
    {
        var inner = n.Args[0];
        var r = Push(SK.VT, n);
        E($"memset(&{r.N}, 0, sizeof({r.N})); if ({o.N}) {{ {r.N}.{NField(n, "value")} = *({C.CType(inner)}*)cil_unbox({o.N}, &{C.TD(inner)}); {r.N}.{NField(n, "hasValue")} = 1; }}");
    }

    /// <summary>`box T; brtrue/brfalse` (C# `x != null` on a type parameter): a boxed value type is never null.</summary>
    bool BoxFeedsBranchOnly(TType t)
    {
        if (!TS.IsValueType(t) || IsNullable(t) || nextIns == null || targets.Contains(nextIns.Offset)) return false;
        return nextIns.Op is System.Reflection.Metadata.ILOpCode.Brtrue or System.Reflection.Metadata.ILOpCode.Brtrue_s
            or System.Reflection.Metadata.ILOpCode.Brfalse or System.Reflection.Metadata.ILOpCode.Brfalse_s;
    }
}
