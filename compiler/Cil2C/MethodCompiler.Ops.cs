using System.Reflection.Metadata;
using System.Text;

namespace Cil2C;

// Per-opcode dispatch (ECMA-335 Partition III). Helpers are in MethodCompiler.Helpers.cs.
public sealed partial class MethodCompiler
{
    void LdArg(int i) => PushE(C.KindOf(args[i]), args[i], LoadExpr($"a{i}", args[i]));
    void LdLoc(int i) => PushE(C.KindOf(locals[i]), locals[i], LoadExpr($"l{i}", locals[i]));
    void StLoc(int i) { var v = Pop(); E($"l{i} = {StoreExpr(v, locals[i])};"); }
    void LdcI4(int v) => PushE(SK.I4, C.TInt32, I4Lit(v));

    void Op(Instr ins)
    {
        switch (ins.Op)
        {
            case ILOpCode.Nop: case ILOpCode.Break: case ILOpCode.Volatile: case ILOpCode.Unaligned: case ILOpCode.Tail: case ILOpCode.Readonly:
                return;
            case ILOpCode.Constrained: constrained = TypeTok(ins); return;

            case ILOpCode.Ldarg_0: LdArg(0); return;
            case ILOpCode.Ldarg_1: LdArg(1); return;
            case ILOpCode.Ldarg_2: LdArg(2); return;
            case ILOpCode.Ldarg_3: LdArg(3); return;
            case ILOpCode.Ldarg_s: case ILOpCode.Ldarg: LdArg((int)ins.I); return;
            case ILOpCode.Ldarga_s: case ILOpCode.Ldarga: { int i = (int)ins.I; PushE(SK.Ref, TS.ByRef(args[i]), $"(void*)&a{i}"); return; }
            case ILOpCode.Starg_s: case ILOpCode.Starg: { int i = (int)ins.I; var v = Pop(); E($"a{i} = {StoreExpr(v, args[i])};"); return; }
            case ILOpCode.Ldloc_0: LdLoc(0); return;
            case ILOpCode.Ldloc_1: LdLoc(1); return;
            case ILOpCode.Ldloc_2: LdLoc(2); return;
            case ILOpCode.Ldloc_3: LdLoc(3); return;
            case ILOpCode.Ldloc_s: case ILOpCode.Ldloc: LdLoc((int)ins.I); return;
            case ILOpCode.Ldloca_s: case ILOpCode.Ldloca: { int i = (int)ins.I; PushE(SK.Ref, TS.ByRef(locals[i]), $"(void*)&l{i}"); return; }
            case ILOpCode.Stloc_0: StLoc(0); return;
            case ILOpCode.Stloc_1: StLoc(1); return;
            case ILOpCode.Stloc_2: StLoc(2); return;
            case ILOpCode.Stloc_3: StLoc(3); return;
            case ILOpCode.Stloc_s: case ILOpCode.Stloc: StLoc((int)ins.I); return;

            case ILOpCode.Ldnull: PushE(SK.O, C.TObject, "NULL"); return;
            case ILOpCode.Ldc_i4_m1: LdcI4(-1); return;
            case ILOpCode.Ldc_i4_0: LdcI4(0); return;
            case ILOpCode.Ldc_i4_1: LdcI4(1); return;
            case ILOpCode.Ldc_i4_2: LdcI4(2); return;
            case ILOpCode.Ldc_i4_3: LdcI4(3); return;
            case ILOpCode.Ldc_i4_4: LdcI4(4); return;
            case ILOpCode.Ldc_i4_5: LdcI4(5); return;
            case ILOpCode.Ldc_i4_6: LdcI4(6); return;
            case ILOpCode.Ldc_i4_7: LdcI4(7); return;
            case ILOpCode.Ldc_i4_8: LdcI4(8); return;
            case ILOpCode.Ldc_i4_s: case ILOpCode.Ldc_i4: LdcI4((int)ins.I); return;
            case ILOpCode.Ldc_i8: PushE(SK.I8, C.TInt64, I8Lit(ins.I)); return;
            case ILOpCode.Ldc_r4: PushE(SK.F4, C.TSingle, FloatLit((float)ins.R)); return;
            case ILOpCode.Ldc_r8: PushE(SK.F8, C.TDouble, DoubleLit(ins.R)); return;
            case ILOpCode.Ldstr: PushE(SK.O, C.TString, $"(void*)&str_{C.StrLit(TS.UserString(Mod, ins.Token))}.o"); return;

            case ILOpCode.Dup:
                {
                    var v = st[^1];
                    if (v.TokenField != null) { st.Add(v.Clone()); return; }
                    var d = Push(v.K, v.T); E($"{d.N} = {v.N};"); return;
                }
            case ILOpCode.Pop: Pop(); return;

            case ILOpCode.Call: if (!MdArrayOp(ins)) Call(TS.ResolveMethod(Mod, Tok(ins), ctx), false); return;
            case ILOpCode.Callvirt: if (!MdArrayOp(ins)) Call(TS.ResolveMethod(Mod, Tok(ins), ctx), true); return;
            case ILOpCode.Newobj: if (!MdArrayOp(ins)) NewObj(TS.ResolveMethod(Mod, Tok(ins), ctx)); return;
            case ILOpCode.Ret:
                {
                    var rt = M.Sig.ReturnType;
                    if (rt == C.TVoid) E("return;");
                    else { var v = Pop(); E($"return {StoreExpr(v, rt)};"); }
                    st.Clear(); reachable = false; return;
                }

            case ILOpCode.Br: case ILOpCode.Br_s: Goto(ins.Target); reachable = false; return;
            case ILOpCode.Brfalse: case ILOpCode.Brfalse_s:
                { var v = Pop(); Record(ins.Target); E($"if (!({Truth(v)})) goto {LabelFor(ins.Target, cur)};"); return; }
            case ILOpCode.Brtrue: case ILOpCode.Brtrue_s:
                { var v = Pop(); Record(ins.Target); E($"if ({Truth(v)}) goto {LabelFor(ins.Target, cur)};"); return; }
            case ILOpCode.Beq: case ILOpCode.Beq_s: CmpBr("==", false, ins); return;
            case ILOpCode.Bne_un: case ILOpCode.Bne_un_s: CmpBr("!=", true, ins); return;
            case ILOpCode.Bge: case ILOpCode.Bge_s: CmpBr(">=", false, ins); return;
            case ILOpCode.Bge_un: case ILOpCode.Bge_un_s: CmpBr(">=", true, ins); return;
            case ILOpCode.Bgt: case ILOpCode.Bgt_s: CmpBr(">", false, ins); return;
            case ILOpCode.Bgt_un: case ILOpCode.Bgt_un_s: CmpBr(">", true, ins); return;
            case ILOpCode.Ble: case ILOpCode.Ble_s: CmpBr("<=", false, ins); return;
            case ILOpCode.Ble_un: case ILOpCode.Ble_un_s: CmpBr("<=", true, ins); return;
            case ILOpCode.Blt: case ILOpCode.Blt_s: CmpBr("<", false, ins); return;
            case ILOpCode.Blt_un: case ILOpCode.Blt_un_s: CmpBr("<", true, ins); return;
            case ILOpCode.Switch:
                {
                    var v = Pop();
                    var w = new StringBuilder($"switch ({v.N}) {{");
                    for (int i = 0; i < ins.Targets.Length; i++) { Record(ins.Targets[i]); w.Append($" case {i}: goto {LabelFor(ins.Targets[i], cur)};"); }
                    w.Append(" default: break; }");
                    E(w.ToString());
                    return;
                }
            case ILOpCode.Ceq: Cmp("==", false); return;
            case ILOpCode.Cgt: Cmp(">", false); return;
            case ILOpCode.Cgt_un: Cmp(">", true); return;
            case ILOpCode.Clt: Cmp("<", false); return;
            case ILOpCode.Clt_un: Cmp("<", true); return;

            case ILOpCode.Leave: case ILOpCode.Leave_s: EmitLeave(ins.Target); return;
            case ILOpCode.Endfinally:
                {
                    var r = InnermostHandler(cur, true);
                    E(r.IsFault ? $"cil_throw(finex{r.Id});" : $"@@ENDFINALLY{r.Id}@@");
                    st.Clear(); reachable = false; return;
                }
            case ILOpCode.Throw: { var v = Pop(); E($"cil_throw({v.N});"); st.Clear(); reachable = false; return; }
            case ILOpCode.Rethrow: { var r = InnermostHandler(cur, false); E($"cil_throw(ex{r.Id});"); st.Clear(); reachable = false; return; }

            // ---- indirect loads/stores
            case ILOpCode.Ldind_i1: LdInd("int8_t", C.TInt32); return;
            case ILOpCode.Ldind_u1: LdInd("uint8_t", C.TInt32); return;
            case ILOpCode.Ldind_i2: LdInd("int16_t", C.TInt32); return;
            case ILOpCode.Ldind_u2: LdInd("uint16_t", C.TInt32); return;
            case ILOpCode.Ldind_i4: LdInd("int32_t", C.TInt32); return;
            case ILOpCode.Ldind_u4: LdInd("uint32_t", C.TInt32); return;
            case ILOpCode.Ldind_i8: LdInd("int64_t", C.TInt64); return;
            case ILOpCode.Ldind_i: LdInd("intptr_t", C.TIntPtr); return;
            case ILOpCode.Ldind_r4: LdInd("float", C.TSingle); return;
            case ILOpCode.Ldind_r8: LdInd("double", C.TDouble); return;
            case ILOpCode.Ldind_ref: { var p = Pop(); var et = p.T is ByRefType br ? br.Elem : C.TObject; PushE(SK.O, et, $"*(void**){p.N}"); return; }
            case ILOpCode.Stind_i1: StInd("int8_t"); return;
            case ILOpCode.Stind_i2: StInd("int16_t"); return;
            case ILOpCode.Stind_i4: StInd("int32_t"); return;
            case ILOpCode.Stind_i8: StInd("int64_t"); return;
            case ILOpCode.Stind_i: StInd("intptr_t"); return;
            case ILOpCode.Stind_r4: StInd("float"); return;
            case ILOpCode.Stind_r8: StInd("double"); return;
            case ILOpCode.Stind_ref: StInd("void*"); return;

            // ---- arithmetic
            case ILOpCode.Add: Arith("+"); return;
            case ILOpCode.Sub: Arith("-"); return;
            case ILOpCode.Mul: Arith("*"); return;
            case ILOpCode.Div: DivRem("div", false); return;
            case ILOpCode.Div_un: DivRem("div", true); return;
            case ILOpCode.Rem: DivRem("rem", false); return;
            case ILOpCode.Rem_un: DivRem("rem", true); return;
            case ILOpCode.And: Bitwise("&"); return;
            case ILOpCode.Or: Bitwise("|"); return;
            case ILOpCode.Xor: Bitwise("^"); return;
            case ILOpCode.Shl: Shift("shl"); return;
            case ILOpCode.Shr: Shift("shr"); return;
            case ILOpCode.Shr_un: Shift("shr.un"); return;
            case ILOpCode.Neg: Neg(); return;
            case ILOpCode.Not: { var a = Pop(); var k = a.K == SK.I4 ? SK.I4 : a.K == SK.I8 ? SK.I8 : SK.I; PushE(k, KT(k), $"~{a.N}"); return; }
            case ILOpCode.Add_ovf: OvfArith("add", false); return;
            case ILOpCode.Add_ovf_un: OvfArith("add", true); return;
            case ILOpCode.Sub_ovf: OvfArith("sub", false); return;
            case ILOpCode.Sub_ovf_un: OvfArith("sub", true); return;
            case ILOpCode.Mul_ovf: OvfArith("mul", false); return;
            case ILOpCode.Mul_ovf_un: OvfArith("mul", true); return;
            case ILOpCode.Ckfinite: { var a = Pop(); PushE(SK.F8, C.TDouble, $"cil_ckfinite((double){a.N})"); return; }

            // ---- conversions
            case ILOpCode.Conv_i1: Conv("i1", false, false); return;
            case ILOpCode.Conv_i2: Conv("i2", false, false); return;
            case ILOpCode.Conv_i4: Conv("i4", false, false); return;
            case ILOpCode.Conv_i8: Conv("i8", false, false); return;
            case ILOpCode.Conv_u1: Conv("u1", false, false); return;
            case ILOpCode.Conv_u2: Conv("u2", false, false); return;
            case ILOpCode.Conv_u4: Conv("u4", false, false); return;
            case ILOpCode.Conv_u8: Conv("u8", false, false); return;
            case ILOpCode.Conv_i: Conv("i", false, false); return;
            case ILOpCode.Conv_u: Conv("u", false, false); return;
            case ILOpCode.Conv_r4: Conv("r4", false, false); return;
            case ILOpCode.Conv_r8: Conv("r8", false, false); return;
            case ILOpCode.Conv_r_un: Conv("r.un", false, false); return;
            case ILOpCode.Conv_ovf_i1: Conv("i1", true, false); return;
            case ILOpCode.Conv_ovf_i2: Conv("i2", true, false); return;
            case ILOpCode.Conv_ovf_i4: Conv("i4", true, false); return;
            case ILOpCode.Conv_ovf_i8: Conv("i8", true, false); return;
            case ILOpCode.Conv_ovf_u1: Conv("u1", true, false); return;
            case ILOpCode.Conv_ovf_u2: Conv("u2", true, false); return;
            case ILOpCode.Conv_ovf_u4: Conv("u4", true, false); return;
            case ILOpCode.Conv_ovf_u8: Conv("u8", true, false); return;
            case ILOpCode.Conv_ovf_i: Conv("i", true, false); return;
            case ILOpCode.Conv_ovf_u: Conv("u", true, false); return;
            case ILOpCode.Conv_ovf_i1_un: Conv("i1", true, true); return;
            case ILOpCode.Conv_ovf_i2_un: Conv("i2", true, true); return;
            case ILOpCode.Conv_ovf_i4_un: Conv("i4", true, true); return;
            case ILOpCode.Conv_ovf_i8_un: Conv("i8", true, true); return;
            case ILOpCode.Conv_ovf_u1_un: Conv("u1", true, true); return;
            case ILOpCode.Conv_ovf_u2_un: Conv("u2", true, true); return;
            case ILOpCode.Conv_ovf_u4_un: Conv("u4", true, true); return;
            case ILOpCode.Conv_ovf_u8_un: Conv("u8", true, true); return;
            case ILOpCode.Conv_ovf_i_un: Conv("i", true, true); return;
            case ILOpCode.Conv_ovf_u_un: Conv("u", true, true); return;

            // ---- objects and fields
            case ILOpCode.Ldfld:
                {
                    var f = TS.ResolveField(Mod, Tok(ins), ctx);
                    var o = Pop();
                    if (f.Def.IsStatic) { LdSFld(f); return; }
                    PushE(C.KindOf(f.Type), f.Type, LoadExpr(FieldLval(o, f), f.Type));
                    return;
                }
            case ILOpCode.Ldflda:
                {
                    var f = TS.ResolveField(Mod, Tok(ins), ctx);
                    var o = Pop();
                    if (f.Def.IsStatic) { PushE(SK.Ref, TS.ByRef(f.Type), $"(void*)&{StaticLval(f)}"); return; }
                    PushE(SK.Ref, TS.ByRef(f.Type), $"(void*)&{FieldLval(o, f)}");
                    return;
                }
            case ILOpCode.Stfld:
                {
                    var f = TS.ResolveField(Mod, Tok(ins), ctx);
                    var v = Pop(); var o = Pop();
                    if (f.Def.IsStatic) { E($"{StaticLval(f)} = {StoreExpr(v, f.Type)};"); return; }
                    E($"{FieldLval(o, f)} = {StoreExpr(v, f.Type)};");
                    return;
                }
            case ILOpCode.Ldsfld: LdSFld(TS.ResolveField(Mod, Tok(ins), ctx)); return;
            case ILOpCode.Ldsflda: { var f = TS.ResolveField(Mod, Tok(ins), ctx); PushE(SK.Ref, TS.ByRef(f.Type), $"(void*)&{StaticLval(f)}"); return; }
            case ILOpCode.Stsfld: { var f = TS.ResolveField(Mod, Tok(ins), ctx); var v = Pop(); E($"{StaticLval(f)} = {StoreExpr(v, f.Type)};"); return; }

            case ILOpCode.Ldobj: { var t = TypeTok(ins); var p = Pop(); PushE(C.KindOf(t), t, LoadExpr($"*({C.CType(t)}*){p.N}", t)); return; }
            case ILOpCode.Stobj: { var t = TypeTok(ins); var v = Pop(); var p = Pop(); E($"*({C.CType(t)}*){p.N} = {StoreExpr(v, t)};"); return; }
            case ILOpCode.Cpobj: { var t = TypeTok(ins); var s = Pop(); var d = Pop(); string ct = C.CType(t); E($"*({ct}*){d.N} = *({ct}*){s.N};"); return; }
            case ILOpCode.Initobj:
                {
                    var t = TypeTok(ins); var p = Pop();
                    if (C.KindOf(t) == SK.O) E($"*(void**){p.N} = NULL;");
                    else E($"memset({p.N}, 0, sizeof({C.CType(t)}));");
                    return;
                }
            case ILOpCode.Sizeof: { var t = TypeTok(ins); PushE(SK.I4, C.TInt32, $"(int32_t)sizeof({C.CType(t)})"); return; }
            case ILOpCode.Cpblk: { var n = Pop(); var s = Pop(); var d = Pop(); E($"memmove((void*){d.N}, (const void*){s.N}, (size_t){n.N});"); return; }
            case ILOpCode.Initblk: { var n = Pop(); var v = Pop(); var d = Pop(); E($"memset((void*){d.N}, (int){v.N}, (size_t){n.N});"); return; }

            case ILOpCode.Box: Box(TypeTok(ins)); return;
            case ILOpCode.Unbox_any:
                {
                    var t = TypeTok(ins); var o = Pop();
                    if (!TS.IsValueType(t)) { PushE(SK.O, t, $"cil_castclass({o.N}, &{C.TD(t)})"); return; }
                    if (IsNullable(t)) { UnboxNullable((NamedType)t, o); return; }
                    PushE(C.KindOf(t), t, LoadExpr($"*({C.CType(t)}*)cil_unbox({o.N}, &{C.TD(t)})", t));
                    return;
                }
            case ILOpCode.Unbox: { var t = TypeTok(ins); CheckNotNullable(t); var o = Pop(); PushE(SK.Ref, TS.ByRef(t), $"cil_unbox({o.N}, &{C.TD(t)})"); return; }
            case ILOpCode.Castclass: { var t = TypeTok(ins); if (IsNullable(t)) t = ((NamedType)t).Args[0]; var o = Pop(); PushE(SK.O, t, $"cil_castclass({o.N}, &{C.TD(t)})"); return; }
            case ILOpCode.Isinst: { var t = TypeTok(ins); if (IsNullable(t)) t = ((NamedType)t).Args[0]; var o = Pop(); PushE(SK.O, t, $"cil_isinst({o.N}, &{C.TD(t)})"); return; }
            case ILOpCode.Ldftn: LdFtn(TS.ResolveMethod(Mod, Tok(ins), ctx)); return;
            case ILOpCode.Ldvirtftn: LdVirtFtn(TS.ResolveMethod(Mod, Tok(ins), ctx)); return;

            // ---- arrays
            case ILOpCode.Newarr:
                {
                    var et = TypeTok(ins); var n = Pop();
                    var at = TS.SZArray(et);
                    C.Construct(at);
                    PushE(SK.O, at, $"cil_new_array(&{C.TD(at)}, (intptr_t){n.N})");
                    return;
                }
            case ILOpCode.Ldlen: { var a = Pop(); PushE(SK.I, C.TIntPtr, $"(intptr_t)cil_arr_len({a.N})"); return; }
            case ILOpCode.Ldelema: { var t = TypeTok(ins); var i = Pop(); var a = Pop(); PushE(SK.Ref, TS.ByRef(t), $"cil_elem_addr({a.N}, (intptr_t){i.N}, sizeof({C.CType(t)}))"); return; }
            case ILOpCode.Ldelem_i1: LdElem("int8_t", C.TInt32); return;
            case ILOpCode.Ldelem_u1: LdElem("uint8_t", C.TInt32); return;
            case ILOpCode.Ldelem_i2: LdElem("int16_t", C.TInt32); return;
            case ILOpCode.Ldelem_u2: LdElem("uint16_t", C.TInt32); return;
            case ILOpCode.Ldelem_i4: LdElem("int32_t", C.TInt32); return;
            case ILOpCode.Ldelem_u4: LdElem("uint32_t", C.TInt32); return;
            case ILOpCode.Ldelem_i8: LdElem("int64_t", C.TInt64); return;
            case ILOpCode.Ldelem_i: LdElem("intptr_t", C.TIntPtr); return;
            case ILOpCode.Ldelem_r4: LdElem("float", C.TSingle); return;
            case ILOpCode.Ldelem_r8: LdElem("double", C.TDouble); return;
            case ILOpCode.Ldelem_ref: LdElem("void*", null); return;
            case ILOpCode.Ldelem: LdElemT(TypeTok(ins)); return;
            case ILOpCode.Stelem_i1: StElem("int8_t"); return;
            case ILOpCode.Stelem_i2: StElem("int16_t"); return;
            case ILOpCode.Stelem_i4: StElem("int32_t"); return;
            case ILOpCode.Stelem_i8: StElem("int64_t"); return;
            case ILOpCode.Stelem_i: StElem("intptr_t"); return;
            case ILOpCode.Stelem_r4: StElem("float"); return;
            case ILOpCode.Stelem_r8: StElem("double"); return;
            case ILOpCode.Stelem_ref: StElemRef(); return;
            case ILOpCode.Stelem: StElemT(TypeTok(ins)); return;

            case ILOpCode.Ldtoken:
                {
                    var h = Tok(ins);
                    if (h.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        // typeof(T): a System.RuntimeTypeHandle whose `value` is the address of T's
                        // type descriptor (System.Type.GetTypeFromHandle reads the name from it).
                        var tt = TypeTok(ins);
                        var rth = TS.CorlibType("System.RuntimeTypeHandle");
                        var vf = rth.Def.Fields.FirstOrDefault(f => f.Name == "value" && !f.IsStatic)
                            ?? throw new CompileError("the corlib's System.RuntimeTypeHandle has no field `value`");
                        string td = C.TD(tt);
                        var r = Push(SK.VT, rth);
                        E($"memset(&{r.N}, 0, sizeof({r.N})); {r.N}.{C.FieldName(vf)} = (intptr_t)&{td};");
                        return;
                    }
                    if (h.Kind != HandleKind.FieldDefinition) throw new CompileError("ldtoken of methods is not supported");
                    st.Add(new SV { K = SK.I, T = C.TIntPtr, N = "0", TokenField = TS.GetFieldDef(Mod, (FieldDefinitionHandle)h) });
                    return;
                }

            default:
                throw new CompileError($"opcode {ins.Op} is not supported");
        }
    }
}
