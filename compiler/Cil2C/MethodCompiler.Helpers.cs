using System.Text;

namespace Cil2C;

// Helpers for MethodCompiler.Ops.cs: arithmetic, conversions, fields, boxing, calls.
public sealed partial class MethodCompiler
{
    void CheckNotNullable(TType t)
    {
        if (t is NamedType n && n.Def.FullName == "System.Nullable`1") throw new CompileError("Nullable<T> is not supported yet");
    }

    void LdInd(string ct, TType rt) { var p = Pop(); var k = C.KindOf(rt); PushE(k, rt, $"({StackCType(k, rt)})*({ct}*){p.N}"); }
    void StInd(string ct) { var v = Pop(); var p = Pop(); E($"*({ct}*){p.N} = ({ct}){v.N};"); }

    void LdElem(string ct, TType rt)
    {
        var i = Pop(); var a = Pop();
        if (rt == null)
        {
            var et = a.T is ArrayType at ? at.Elem : C.TObject;
            PushE(SK.O, et, $"*(void**)cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof(void*))");
            return;
        }
        var k = C.KindOf(rt);
        PushE(k, rt, $"({StackCType(k, rt)})*({ct}*)cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof({ct}))");
    }
    void LdElemT(TType t)
    {
        var i = Pop(); var a = Pop();
        string ct = C.CType(t);
        PushE(C.KindOf(t), t, LoadExpr($"*({ct}*)cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof({ct}))", t));
    }
    void StElem(string ct) { var v = Pop(); var i = Pop(); var a = Pop(); E($"*({ct}*)cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof({ct})) = ({ct}){v.N};"); }
    void StElemRef() { var v = Pop(); var i = Pop(); var a = Pop(); E($"cil_stelem_ref({a.N}, (intptr_t){i.N}, {v.N});"); }
    void StElemT(TType t)
    {
        if (C.KindOf(t) == SK.O) { StElemRef(); return; }
        var v = Pop(); var i = Pop(); var a = Pop();
        string ct = C.CType(t);
        E($"*({ct}*)cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof({ct})) = {StoreExpr(v, t)};");
    }

    // ---- arithmetic

    static SK IntKind(SV a, SV b) => (a.K == SK.I8 || b.K == SK.I8) ? SK.I8 : (a.K == SK.I || b.K == SK.I) ? SK.I : SK.I4;

    void Arith(string op)
    {
        var b = Pop(); var a = Pop();
        if (IsF(a) || IsF(b))
        {
            if (a.K == SK.F8 || b.K == SK.F8) PushE(SK.F8, C.TDouble, $"(double){a.N} {op} (double){b.N}");
            else PushE(SK.F4, C.TSingle, $"{a.N} {op} {b.N}");
            return;
        }
        if (IsP(a) || IsP(b))
        {
            if (IsP(a) && IsP(b) && op == "-") { PushE(SK.I, C.TIntPtr, $"(intptr_t)((char*){a.N} - (char*){b.N})"); return; }
            if (IsP(a)) PushE(SK.Ref, a.T, $"(void*)((char*){a.N} {op} (intptr_t){b.N})");
            else PushE(SK.Ref, b.T, $"(void*)((char*){b.N} + (intptr_t){a.N})");
            return;
        }
        switch (IntKind(a, b))
        {
            // wrap-around arithmetic in unsigned types: signed overflow is UB in C
            case SK.I4: PushE(SK.I4, C.TInt32, $"(int32_t)((uint32_t){a.N} {op} (uint32_t){b.N})"); break;
            case SK.I8: PushE(SK.I8, C.TInt64, $"(int64_t)((uint64_t){a.N} {op} (uint64_t){b.N})"); break;
            default: PushE(SK.I, C.TIntPtr, $"(intptr_t)((uintptr_t)(intptr_t){a.N} {op} (uintptr_t)(intptr_t){b.N})"); break;
        }
    }

    void Neg()
    {
        var a = Pop();
        switch (a.K)
        {
            case SK.F4: PushE(SK.F4, C.TSingle, $"-{a.N}"); break;
            case SK.F8: PushE(SK.F8, C.TDouble, $"-{a.N}"); break;
            case SK.I4: PushE(SK.I4, C.TInt32, $"(int32_t)(0u - (uint32_t){a.N})"); break;
            case SK.I8: PushE(SK.I8, C.TInt64, $"(int64_t)(0ull - (uint64_t){a.N})"); break;
            default: PushE(SK.I, C.TIntPtr, $"(intptr_t)((uintptr_t)0 - (uintptr_t){a.N})"); break;
        }
    }

    void Bitwise(string op)
    {
        var b = Pop(); var a = Pop();
        switch (IntKind(a, b))
        {
            case SK.I4: PushE(SK.I4, C.TInt32, $"{a.N} {op} {b.N}"); break;
            case SK.I8: PushE(SK.I8, C.TInt64, $"(int64_t){a.N} {op} (int64_t){b.N}"); break;
            default: PushE(SK.I, C.TIntPtr, $"(intptr_t){a.N} {op} (intptr_t){b.N}"); break;
        }
    }

    void DivRem(string what, bool un)
    {
        var b = Pop(); var a = Pop();
        if (IsF(a) || IsF(b))
        {
            bool dbl = a.K == SK.F8 || b.K == SK.F8;
            if (what == "div") { if (dbl) PushE(SK.F8, C.TDouble, $"(double){a.N} / (double){b.N}"); else PushE(SK.F4, C.TSingle, $"{a.N} / {b.N}"); }
            else { if (dbl) PushE(SK.F8, C.TDouble, $"fmod((double){a.N}, (double){b.N})"); else PushE(SK.F4, C.TSingle, $"fmodf({a.N}, {b.N})"); }
            return;
        }
        var k = IntKind(a, b);
        string suf = k == SK.I4 ? "i4" : k == SK.I8 ? "i8" : "i";
        string ct = StackCType(k, null);
        PushE(k, KT(k), $"cil_{what}{(un ? "_un" : "")}_{suf}(({ct}){a.N}, ({ct}){b.N})");
    }

    void OvfArith(string what, bool un)
    {
        var b = Pop(); var a = Pop();
        var k = IntKind(a, b);
        if (IsP(a) || IsP(b)) k = SK.I;
        string suf = k == SK.I4 ? "i4" : k == SK.I8 ? "i8" : "i";
        string ct = StackCType(k, null);
        PushE(k, KT(k), $"cil_{what}_ovf{(un ? "_un" : "")}_{suf}(({ct}){a.N}, ({ct}){b.N})");
    }

    void Shift(string what)
    {
        var b = Pop(); var a = Pop();
        var k = a.K == SK.I8 ? SK.I8 : a.K == SK.I4 ? SK.I4 : SK.I;
        string mask = k == SK.I4 ? "31" : k == SK.I8 ? "63" : "(CIL_PTR_BITS - 1)";
        string sh = $"((int32_t){b.N} & {mask})";
        string s = k == SK.I4 ? "int32_t" : k == SK.I8 ? "int64_t" : "intptr_t";
        string u = k == SK.I4 ? "uint32_t" : k == SK.I8 ? "uint64_t" : "uintptr_t";
        string e = what switch
        {
            "shl" => $"({s})(({u}){a.N} << {sh})",
            "shr" => $"({s})(({s}){a.N} >> {sh})",
            _ => $"({s})(({u}){a.N} >> {sh})",
        };
        PushE(k, KT(k), e);
    }

    // ---- conversions

    static readonly Dictionary<string, (string ct, string lo, string hi, string uhi, string flo, string fhi)> OvfRanges = new()
    {
        ["i1"] = ("int8_t", "-128", "127", "127u", "-128.0", "128.0"),
        ["u1"] = ("uint8_t", "0", "255", "255u", "0.0", "256.0"),
        ["i2"] = ("int16_t", "-32768", "32767", "32767u", "-32768.0", "32768.0"),
        ["u2"] = ("uint16_t", "0", "65535", "65535u", "0.0", "65536.0"),
        ["i4"] = ("int32_t", "INT32_MIN", "INT32_MAX", "(uint64_t)INT32_MAX", "-2147483648.0", "2147483648.0"),
        ["u4"] = ("uint32_t", "0", "(int64_t)UINT32_MAX", "UINT32_MAX", "0.0", "4294967296.0"),
        ["i8"] = ("int64_t", "INT64_MIN", "INT64_MAX", "(uint64_t)INT64_MAX", "-9223372036854775808.0", "9223372036854775808.0"),
        ["u8"] = ("uint64_t", "0", "INT64_MAX", "UINT64_MAX", "0.0", "18446744073709551616.0"),
        ["i"] = ("intptr_t", "(int64_t)INTPTR_MIN", "(int64_t)INTPTR_MAX", "(uint64_t)INTPTR_MAX", "(double)INTPTR_MIN", "(-(double)INTPTR_MIN)"),
        ["u"] = ("uintptr_t", "0", "(int64_t)((uint64_t)UINTPTR_MAX > (uint64_t)INT64_MAX ? (uint64_t)INT64_MAX : (uint64_t)UINTPTR_MAX)", "(uint64_t)UINTPTR_MAX", "0.0", "((double)UINTPTR_MAX + 1.0)"),
    };

    void Conv(string target, bool ovf, bool un)
    {
        var v = Pop();
        string x = v.N;
        SK k = v.K;
        if (k is SK.O or SK.Ref) { x = $"(intptr_t){x}"; k = SK.I; }
        bool isF = k is SK.F4 or SK.F8;
        SK rk = target switch { "i8" or "u8" => SK.I8, "i" or "u" => SK.I, "r4" => SK.F4, "r8" or "r.un" => SK.F8, _ => SK.I4 };
        string e;
        if (!ovf)
        {
            e = target switch
            {
                "i1" => isF ? $"(int32_t)(int8_t)cil_f2i4({x})" : $"(int32_t)(int8_t){x}",
                "u1" => isF ? $"(int32_t)(uint8_t)cil_f2u4({x})" : $"(int32_t)(uint8_t){x}",
                "i2" => isF ? $"(int32_t)(int16_t)cil_f2i4({x})" : $"(int32_t)(int16_t){x}",
                "u2" => isF ? $"(int32_t)(uint16_t)cil_f2u4({x})" : $"(int32_t)(uint16_t){x}",
                "i4" => isF ? $"cil_f2i4({x})" : $"(int32_t){x}",
                "u4" => isF ? $"(int32_t)cil_f2u4({x})" : $"(int32_t)(uint32_t){x}",
                "i8" => isF ? $"cil_f2i8({x})" : $"(int64_t){x}",
                "u8" => isF ? $"(int64_t)cil_f2u8({x})" : k == SK.I4 ? $"(int64_t)(uint32_t){x}" : k == SK.I ? $"(int64_t)(uintptr_t){x}" : $"(int64_t){x}",
                "i" => isF ? $"(intptr_t)cil_f2i8({x})" : $"(intptr_t){x}",
                "u" => isF ? $"(intptr_t)(uintptr_t)cil_f2u8({x})" : k == SK.I4 ? $"(intptr_t)(uint32_t){x}" : k == SK.I8 ? $"(intptr_t)(uintptr_t)(uint64_t){x}" : $"(intptr_t){x}",
                "r4" => $"(float){x}",
                "r8" => $"(double){x}",
                "r.un" => k == SK.I4 ? $"(double)(uint32_t){x}" : k == SK.I8 ? $"(double)(uint64_t){x}" : isF ? $"(double){x}" : $"(double)(uintptr_t){x}",
                _ => throw new CompileError("conv." + target),
            };
        }
        else
        {
            var r = OvfRanges[target];
            string chk;
            if (isF) chk = $"cil_ovf_fchk((double){x}, {r.flo}, {r.fhi})";
            else if (!un) chk = $"cil_chk_s((int64_t){x}, {r.lo}, {r.hi})";
            else
            {
                string src = k == SK.I4 ? $"(uint64_t)(uint32_t){x}" : k == SK.I8 ? $"(uint64_t){x}" : $"(uint64_t)(uintptr_t){x}";
                chk = $"cil_chk_u({src}, {r.uhi})";
            }
            e = rk switch
            {
                SK.I4 => $"(int32_t)({r.ct}){chk}",
                SK.I8 => $"(int64_t)({r.ct}){chk}",
                _ => $"(intptr_t)({r.ct}){chk}",
            };
        }
        PushE(rk, KT(rk), e);
    }

    // ---- fields

    string FieldLval(SV o, FieldRef f)
    {
        var owner = f.Owner;
        if (owner == C.TString)
        {
            string s = $"((cil_string*)cil_nullchk({o.N}))";
            return f.Def.Name switch { "_length" => s + "->length", "_firstChar" => s + "->chars[0]", _ => throw new CompileError("unknown String field " + f.Def.Name) };
        }
        if (TS.PrimName(owner) != null || TS.IsEnum(owner))
        {
            // primitive/enum: the single instance field is the value itself
            if (o.K is SK.Ref or SK.I or SK.O) return $"(*({C.CType(f.Type)}*){o.N})";
            return o.N;
        }
        if (o.K == SK.VT) return $"{o.N}.{C.FieldName(f.Def)}";
        bool cls = !TS.IsValueType(owner);
        string p = cls ? $"cil_nullchk({o.N})" : o.N;
        return $"(({C.StructName(owner)}*){p})->{C.FieldName(f.Def)}";
    }

    string StaticLval(FieldRef f)
    {
        var chk = C.CctorCheck(f.Owner, M, true);
        if (chk != null) E(chk);
        return C.StaticField(f);
    }

    void LdSFld(FieldRef f)
    {
        string n = StaticLval(f);
        PushE(C.KindOf(f.Type), f.Type, LoadExpr(n, f.Type));
    }

    // ---- boxing

    void BoxInto(TType t, string valueExpr)
    {
        C.Construct(t);
        temps["cbx"] = "void*";
        string bx = C.BoxName(t);
        E($"cbx = cil_gc_alloc(&{C.TD(t)}, sizeof({bx})); (({bx}*)cbx)->v = {valueExpr};");
    }

    void Box(TType t)
    {
        var v = Pop();
        if (!TS.IsValueType(t)) { st.Add(v); return; }   // box of a reference type is a no-op
        if (IsNullable(t)) { BoxNullable((NamedType)t, v); return; }
        if (BoxFeedsBranchOnly(t)) { PushE(SK.O, t, "(void*)&cil_nonnull_marker"); return; }
        BoxInto(t, StoreExpr(v, t));
        PushE(SK.O, t, "cbx");
    }

    // ---- calls

    string FnPtrType(MethodInst m)
    {
        var ps = new List<string> { "void*" };
        ps.AddRange(m.Sig.ParameterTypes.Select(p => C.CType(p)));
        return $"{C.CType(m.Sig.ReturnType)} (*)({string.Join(", ", ps)})";
    }

    void Call(MethodInst m, bool virt)
    {
        var d = m.Def;
        if (d.Owner.M == TS.Corlib && d.Owner.FullName == "System.Runtime.CompilerServices.RuntimeHelpers" && d.Name == "InitializeArray")
        {
            InitArray();
            return;
        }
        int np = m.Sig.ParameterTypes.Length;
        bool inst = m.Sig.Header.IsInstance;
        var a = PopN(np + (inst ? 1 : 0));
        var ps = new List<string>();
        for (int i = 0; i < np; i++) ps.Add(StoreExpr(a[i + (inst ? 1 : 0)], m.Sig.ParameterTypes[i]));
        var ct = constrained; constrained = null;
        string callee, thisArg = null;
        if (inst)
        {
            var th = a[0];
            if (th.TokenField != null) throw new CompileError("ldtoken result used as `this`");
            string thisE = th.N;
            if (ct != null)
            {
                if (!TS.IsValueType(ct)) thisE = $"(*(void**){th.N})";
                else
                {
                    var impl = C.ResolveConstrained((NamedType)ct, m);
                    if (impl != null && impl.Owner == ct) { m = impl; d = m.Def; virt = false; }
                    else
                    {
                        BoxInto(ct, $"*({C.CType(ct)}*){th.N}");
                        thisE = "cbx";
                        if (impl != null) { m = impl; d = m.Def; virt = false; }
                    }
                }
            }
            bool virtualDispatch = virt && d.IsVirtual && !d.IsFinal && !m.Owner.Def.IsSealed;
            if (virt && m.Owner.Def.IsInterface)
            {
                callee = $"(({FnPtrType(m)})cil_itf_lookup({thisE}, &{C.TD(m.Owner)})[{C.ItfIndex(m)}])";
                thisArg = thisE;
            }
            else if (virtualDispatch)
            {
                callee = $"(({FnPtrType(m)})CIL_VSLOT({thisE}, {C.SlotOf(m)}))";
                thisArg = thisE;
            }
            else
            {
                callee = C.Callee(m);
                thisArg = virt ? $"({C.ThisCType(m)})cil_nullchk({thisE})" : $"({C.ThisCType(m)}){thisE}";
            }
        }
        else
        {
            var chk = C.CctorCheck(m.Owner, M, false);
            if (chk != null) E(chk);
            callee = C.Callee(m);
        }
        var all = new List<string>();
        if (thisArg != null) all.Add(thisArg);
        all.AddRange(ps);
        string call = $"{callee}({string.Join(", ", all)})";
        var rt = m.Sig.ReturnType;
        if (rt == C.TVoid) E(call + ";");
        else PushE(C.KindOf(rt), rt, LoadExpr(call, rt));
    }

    void NewObj(MethodInst ctor)
    {
        var t = ctor.Owner;
        if (t == C.TString)
        {
            // newobj String::.ctor(args) -> call String::Ctor(args) (static factory in the corlib)
            string key = string.Join(",", ctor.Sig.ParameterTypes.Select(p => p.Key));
            var f = t.Def.Methods.FirstOrDefault(md => md.Name == "Ctor" && md.IsStatic && string.Join(",", md.OpenSig.ParameterTypes.Select(p => p.Key)) == key)
                ?? throw new CompileError("the corlib has no String.Ctor(" + key + ")");
            Call(TS.Method(t, f, null), false);
            return;
        }
        if (C.IsDelegate(t)) { NewDelegate(t); return; }
        int np = ctor.Sig.ParameterTypes.Length;
        var a = PopN(np);
        var ps = new StringBuilder();
        for (int i = 0; i < np; i++) ps.Append(", ").Append(StoreExpr(a[i], ctor.Sig.ParameterTypes[i]));
        var chk = C.CctorCheck(t, M, false);
        if (chk != null) E(chk);
        string fn = C.Callee(ctor);
        if (TS.IsValueType(t))
        {
            string ct = C.CType(t);
            E($"{{ {ct} nt; memset(&nt, 0, sizeof(nt)); {fn}(&nt{ps});");
            var r = Push(C.KindOf(t), t);
            E($"  {r.N} = {LoadExpr("nt", t)}; }}");
        }
        else
        {
            C.Construct(t);
            E($"{{ void* nt = cil_gc_alloc(&{C.TD(t)}, sizeof({C.StructName(t)})); {fn}(nt{ps});");
            var r = Push(SK.O, t);
            E($"  {r.N} = nt; }}");
        }
    }

    void InitArray()
    {
        var fh = Pop(); var arr = Pop();
        if (fh.TokenField == null) throw new CompileError("InitializeArray without a preceding ldtoken <field>");
        if (arr.T is not ArrayType at) throw new CompileError("InitializeArray: array type unknown");
        var f = fh.TokenField;
        int rva = f.Def.GetRelativeVirtualAddress();
        int size = C.FieldDataSize(f);
        var bytes = Mod.PE.GetSectionData(rva).GetContent(0, size);
        string name = C.AddRvaData(at.Elem, bytes);
        E($"memcpy(CIL_ARRAY_DATA(cil_nullchk({arr.N})), {name}, sizeof({name}));");
    }
}
