using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace Cil2C;

/// <summary>Evaluation stack kinds (ECMA-335 III.1.1), split by C representation.</summary>
public enum SK { I4, I8, I, F4, F8, O, Ref, VT }

/// <summary>One evaluation stack slot: its kind, static type and the C temp that holds it.</summary>
public sealed class SV
{
    public SK K; public TType T; public string N;
    public FieldDefInfo TokenField;   // result of `ldtoken <field>` (only for InitializeArray)
    public SV Clone() => (SV)MemberwiseClone();
}

/// <summary>A protected region: one try range with its catch clauses, or with one finally/fault.</summary>
sealed class Region
{
    public int Id, TryStart, TryEnd;
    public bool IsFinally, IsFault;
    public readonly List<(TType type, int start, int end)> Catches = new();
    public int HStart, HEnd;                      // finally / fault handler
    public readonly List<string> Conts = new();   // continuation labels for endfinally (index + 1)
    public bool TryContains(int off) => off >= TryStart && off < TryEnd;
    public bool HandlerContains(int off) => (IsFinally || IsFault) ? off >= HStart && off < HEnd : Catches.Any(c => off >= c.start && off < c.end);
    public int HandlerLength => (IsFinally || IsFault) ? HEnd - HStart : Catches.Max(c => c.end - c.start);
}

/// <summary>
/// Translates one method body to C. Every evaluation stack slot becomes a typed C temp
/// named after its depth and kind (s0i, s1o, s2d, s0v1 ...); the stack shape at every
/// instruction follows from one forward pass (ECMA-335 III.1.7.5), so control-flow merges
/// need no moves: the same slot always lives in the same temp.
/// </summary>
public sealed partial class MethodCompiler
{
    readonly Compiler C; readonly TypeSystem TS; readonly MethodInst M; readonly Module Mod; readonly GenCtx ctx;
    List<Instr> code; TType[] locals; TType[] args; bool eh;
    readonly List<Region> regions = new();
    readonly StringBuilder sb = new();
    readonly SortedDictionary<string, string> temps = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> vtIdx = new();
    readonly Dictionary<int, List<SV>> states = new();
    readonly HashSet<int> targets = new();
    List<SV> st = new();
    bool reachable = true;
    TType constrained;
    int cur;
    int leaveCounter;

    public MethodCompiler(Compiler c, MethodInst m) { C = c; TS = c.TS; M = m; Mod = m.Def.Owner.M; ctx = m.Ctx; }

    Instr nextIns;

    public string Compile()
    {
        var special = SpecialBody();
        if (special != null) return special;
        var md = M.Def;
        var body = Mod.PE.GetMethodBody(md.Def.RelativeVirtualAddress);
        locals = body.LocalSignature.IsNil ? Array.Empty<TType>()
            : Mod.MD.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(TS.Provider, ctx).ToArray();
        var a = new List<TType>();
        if (M.Sig.Header.IsInstance) a.Add(TS.IsValueType(M.Owner) ? TS.ByRef(M.Owner) : M.Owner);
        a.AddRange(M.Sig.ParameterTypes);
        args = a.ToArray();
        code = ILDecoder.Decode(body.GetILBytes());
        BuildRegions(body);
        eh = regions.Count > 0;
        foreach (var ins in code)
        {
            if (ins.Target >= 0) targets.Add(ins.Target);
            if (ins.Targets != null) foreach (var t in ins.Targets) targets.Add(t);
        }
        foreach (var r in regions)
        {
            foreach (var c in r.Catches)
            {
                targets.Add(c.start);
                states[c.start] = new List<SV> { new SV { K = SK.O, T = c.type, N = Temp(0, SK.O, null) } };
            }
            if (r.IsFinally || r.IsFault) { targets.Add(r.HStart); states[r.HStart] = new List<SV>(); }
        }
        for (int ii = 0; ii < code.Count; ii++)
        {
            var ins = code[ii];
            nextIns = ii + 1 < code.Count ? code[ii + 1] : null;
            cur = ins.Offset;
            if (states.TryGetValue(cur, out var s)) { if (!reachable) st = Clone(s); }
            else if (!reachable) st = new List<SV>();   // ECMA-335 III.1.7.5: empty after unconditional transfer
            reachable = true;
            Labels(cur);
            try { Op(ins); }
            catch (CompileError e) { throw new CompileError($"{C.Describe(M)} IL_{cur:X4} {ins.Op}: {e.Message}"); }
        }
        foreach (var r in regions) EmitDispatch(r);
        return Assemble();
    }

    // ------------------------------------------------------------------ assembly of the C function

    string Assemble()
    {
        var o = new StringBuilder();
        o.Append("/* ").Append(Comment(C.Describe(M))).Append(" */\n");
        o.Append(C.Prototype(M, eh)).Append("\n{\n");
        if (C.WarmUp >= 0 && sb.Length > C.WarmUp)
        {
            C.Warmed.Add(M);
            o.Append($"    if (cil_warming) return{(M.Sig.ReturnType == C.TVoid ? "" : " " + C.Zero(M.Sig.ReturnType))};\n");
        }
        string q = eh ? " volatile" : "";
        for (int i = 0; i < locals.Length; i++)
        {
            string ct = C.CType(locals[i]);
            if (C.KindOf(locals[i]) == SK.VT) o.Append($"    {ct}{q} l{i}; memset((void*)&l{i}, 0, sizeof(l{i}));\n");
            else o.Append($"    {ct}{q} l{i} = 0;\n");
        }
        foreach (var kv in temps) o.Append($"    {kv.Value} {kv.Key};\n");
        foreach (var r in regions)
        {
            o.Append($"    cil_exframe fr{r.Id};\n");
            if (r.Catches.Count > 0) o.Append($"    void* volatile ex{r.Id} = NULL;\n");
            else o.Append($"    void* volatile finex{r.Id} = NULL; int32_t volatile fincont{r.Id} = 0;\n");
        }
        var text = sb.ToString();
        foreach (var r in regions.Where(r => r.IsFinally))
        {
            var sw = new StringBuilder($"switch (fincont{r.Id}) {{ case 0: cil_throw(finex{r.Id});");
            for (int i = 0; i < r.Conts.Count; i++) sw.Append($" case {i + 1}: goto {r.Conts[i]};");
            sw.Append($" default: cil_throw(finex{r.Id}); }}");
            text = text.Replace($"@@ENDFINALLY{r.Id}@@", sw.ToString());
        }
        o.Append(text);
        o.Append("}\n");
        return o.ToString();
    }

    public static string Comment(string s) => s.Replace("*/", "* /");

    // ------------------------------------------------------------------ evaluation stack

    void E(string s) { sb.Append("    ").Append(s).Append('\n'); }

    string StackCType(SK k, TType t) => k switch
    {
        SK.I4 => "int32_t", SK.I8 => "int64_t", SK.I => "intptr_t", SK.F4 => "float", SK.F8 => "double",
        SK.O or SK.Ref => "void*", SK.VT => C.CType(t), _ => throw new InvalidOperationException(),
    };

    string Temp(int depth, SK k, TType t)
    {
        string ct = StackCType(k, t);
        string suf = k switch { SK.I4 => "i", SK.I8 => "l", SK.I => "n", SK.F4 => "f", SK.F8 => "d", SK.O or SK.Ref => "o", _ => null };
        if (suf == null)
        {
            if (!vtIdx.TryGetValue(ct, out int i)) { i = vtIdx.Count; vtIdx[ct] = i; }
            suf = "v" + i;
        }
        string name = "s" + depth + suf;
        temps[name] = ct;
        return name;
    }

    SV Push(SK k, TType t) { var v = new SV { K = k, T = t, N = Temp(st.Count, k, t) }; st.Add(v); return v; }
    void PushE(SK k, TType t, string expr) { var v = Push(k, t); if (v.N != expr) E($"{v.N} = {expr};"); }
    SV Pop()
    {
        if (st.Count == 0) throw new CompileError("evaluation stack underflow");
        var v = st[^1]; st.RemoveAt(st.Count - 1); return v;
    }
    SV[] PopN(int n) { var r = new SV[n]; for (int i = n - 1; i >= 0; i--) r[i] = Pop(); return r; }
    static List<SV> Clone(List<SV> s) => s.Select(x => x.Clone()).ToList();

    TType KT(SK k) => k switch { SK.I4 => C.TInt32, SK.I8 => C.TInt64, SK.I => C.TIntPtr, SK.F4 => C.TSingle, SK.F8 => C.TDouble, _ => C.TObject };

    /// <summary>Value read from storage of type t, converted to its stack representation.</summary>
    string LoadExpr(string e, TType t)
    {
        var k = C.KindOf(t);
        return k == SK.VT ? e : $"({StackCType(k, t)})({e})";
    }

    /// <summary>Stack value converted to the storage type dst.</summary>
    string StoreExpr(SV v, TType dst)
    {
        if (v.TokenField != null) throw new CompileError("ldtoken result used outside RuntimeHelpers.InitializeArray");
        return C.KindOf(dst) == SK.VT ? v.N : $"({C.CType(dst)}){v.N}";
    }

    static bool IsF(SV v) => v.K is SK.F4 or SK.F8;
    static bool IsP(SV v) => v.K is SK.O or SK.Ref;

    // ------------------------------------------------------------------ exception regions

    void BuildRegions(MethodBodyBlock body)
    {
        foreach (var er in body.ExceptionRegions)
        {
            int ts = er.TryOffset, te = er.TryOffset + er.TryLength;
            switch (er.Kind)
            {
                case ExceptionRegionKind.Catch:
                    {
                        var r = regions.FirstOrDefault(x => x.TryStart == ts && x.TryEnd == te && x.Catches.Count > 0);
                        if (r == null) { r = new Region { TryStart = ts, TryEnd = te }; regions.Add(r); }
                        r.Catches.Add((TS.DecodeTypeHandle(Mod, er.CatchType, ctx), er.HandlerOffset, er.HandlerOffset + er.HandlerLength));
                        break;
                    }
                case ExceptionRegionKind.Finally:
                case ExceptionRegionKind.Fault:
                    regions.Add(new Region { TryStart = ts, TryEnd = te, IsFinally = er.Kind == ExceptionRegionKind.Finally, IsFault = er.Kind == ExceptionRegionKind.Fault, HStart = er.HandlerOffset, HEnd = er.HandlerOffset + er.HandlerLength });
                    break;
                default:
                    throw new CompileError($"{C.Describe(M)}: exception filters are not supported");
            }
        }
        for (int i = 0; i < regions.Count; i++) regions[i].Id = i;
    }

    List<Region> TryStartingAt(int off) => regions.Where(r => r.TryStart == off).OrderByDescending(r => r.TryEnd - r.TryStart).ToList();

    /// <summary>
    /// Label for a branch from `from` to `target`. When protected regions start at target,
    /// a branch from outside must enter through their frame pushes (IL_xxxx_p0 is before
    /// the outermost push); a branch from inside lands after the pushes (IL_xxxx).
    /// </summary>
    string LabelFor(int target, int from)
    {
        var starting = TryStartingAt(target);
        for (int k = 0; k < starting.Count; k++)
            if (!starting[k].TryContains(from)) return $"IL_{target:X4}_p{k}";
        return $"IL_{target:X4}";
    }

    void Labels(int off)
    {
        var starting = TryStartingAt(off);
        for (int k = 0; k < starting.Count; k++)
        {
            var r = starting[k];
            sb.Append($"IL_{off:X4}_p{k}: ;\n");
            E($"cil_push_frame(&fr{r.Id}); if (setjmp(fr{r.Id}.jb) != 0) goto EH{r.Id};");
        }
        if (targets.Contains(off) || starting.Count > 0) sb.Append($"IL_{off:X4}: ;\n");
    }

    void EmitDispatch(Region r)
    {
        sb.Append($"EH{r.Id}: ; /* exception landed in try IL_{r.TryStart:X4}..IL_{r.TryEnd:X4} */\n");
        if (r.Catches.Count > 0)
        {
            E($"ex{r.Id} = fr{r.Id}.exc;");
            foreach (var c in r.Catches)
            {
                string cond = c.type == C.TObject ? "1" : $"cil_isinst(ex{r.Id}, &{C.TD(c.type)})";
                E($"if ({cond}) {{ s0o = ex{r.Id}; goto {LabelFor(c.start, -1)}; }}");
            }
            E($"cil_throw(ex{r.Id});");
        }
        else
        {
            E($"finex{r.Id} = fr{r.Id}.exc; fincont{r.Id} = 0; goto {LabelFor(r.HStart, -1)};");
        }
    }

    Region InnermostHandler(int off, bool finallyLike)
    {
        var r = regions.Where(x => (finallyLike ? (x.IsFinally || x.IsFault) : x.Catches.Count > 0) && x.HandlerContains(off))
                       .OrderBy(x => x.HandlerLength).FirstOrDefault();
        return r ?? throw new CompileError(finallyLike ? "endfinally outside a finally/fault handler" : "rethrow outside a catch handler");
    }

    /// <summary>
    /// leave: pop the frame of every protected region whose try block contains the leave
    /// but not the target (innermost first); for finally regions run the handler first by
    /// setting its continuation number and jumping to it; endfinally jumps back.
    /// </summary>
    void EmitLeave(int target)
    {
        st.Clear();
        var crossed = regions.Where(r => r.TryContains(cur) && !r.TryContains(target)).OrderBy(r => r.TryEnd - r.TryStart).ToList();
        foreach (var r in crossed)
        {
            E($"cil_pop_frame(&fr{r.Id});");
            if (r.IsFinally)
            {
                string lbl = $"LV{leaveCounter++}";
                r.Conts.Add(lbl);
                E($"fincont{r.Id} = {r.Conts.Count}; goto {LabelFor(r.HStart, -1)};");
                sb.Append(lbl).Append(": ;\n");
            }
        }
        Record(target);
        E($"goto {LabelFor(target, cur)};");
        reachable = false;
    }

    // ------------------------------------------------------------------ control flow

    void Record(int t) { if (!states.ContainsKey(t)) states[t] = Clone(st); }
    void Goto(int t) { Record(t); E($"goto {LabelFor(t, cur)};"); }

    static string Truth(SV v) => v.K switch { SK.O or SK.Ref => $"{v.N} != NULL", _ => $"{v.N} != 0" };

    /// <summary>C condition for a CIL comparison; `un` = unsigned for integers, unordered for floats.</summary>
    static string Cond(string op, bool un, SV a, SV b)
    {
        if (IsF(a) || IsF(b))
        {
            if (!un) return $"{a.N} {op} {b.N}";
            return op switch
            {
                "!=" => $"{a.N} != {b.N}",
                "<" => $"!({a.N} >= {b.N})",
                ">" => $"!({a.N} <= {b.N})",
                "<=" => $"!({a.N} > {b.N})",
                ">=" => $"!({a.N} < {b.N})",
                _ => $"{a.N} {op} {b.N}",
            };
        }
        string t, ut;
        if (a.K == SK.I4 && b.K == SK.I4) { t = "int32_t"; ut = "uint32_t"; }
        else if (a.K == SK.I8 || b.K == SK.I8) { t = "int64_t"; ut = "uint64_t"; }
        else { t = "intptr_t"; ut = "uintptr_t"; }
        string ct = un || IsP(a) || IsP(b) ? ut : t;
        return $"({ct}){a.N} {op} ({ct}){b.N}";
    }

    void CmpBr(string op, bool un, Instr ins)
    {
        var b = Pop(); var a = Pop();
        Record(ins.Target);
        E($"if ({Cond(op, un, a, b)}) goto {LabelFor(ins.Target, cur)};");
    }

    void Cmp(string op, bool un)
    {
        var b = Pop(); var a = Pop();
        PushE(SK.I4, C.TInt32, $"({Cond(op, un, a, b)}) ? 1 : 0");
    }

    // ------------------------------------------------------------------ literals

    public static string I4Lit(int v) => v == int.MinValue ? "(-2147483647-1)" : v.ToString(CultureInfo.InvariantCulture);
    public static string I8Lit(long v) => v == long.MinValue ? "(-9223372036854775807LL-1)" : v.ToString(CultureInfo.InvariantCulture) + "LL";

    /// <summary>float literal usable in expressions (NaN/Inf via exact bit patterns).</summary>
    public static string FloatLit(float f)
    {
        if (float.IsNaN(f) || float.IsInfinity(f)) return $"cil_f32_from_bits(0x{BitConverter.SingleToUInt32Bits(f):X8}u)";
        return FloatConst(f);
    }
    public static string DoubleLit(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return $"cil_f64_from_bits(0x{BitConverter.DoubleToUInt64Bits(d):X16}ull)";
        return DoubleConst(d);
    }
    /// <summary>Constant expression (static initializers). Shortest round-trip decimal.</summary>
    public static string FloatConst(float f)
    {
        if (float.IsNaN(f)) return "NAN";
        if (float.IsPositiveInfinity(f)) return "INFINITY";
        if (float.IsNegativeInfinity(f)) return "(-INFINITY)";
        if (f == 0 && float.IsNegative(f)) return "(-0.0f)";
        var s = f.ToString("R", CultureInfo.InvariantCulture);
        if (!s.Contains('.') && !s.Contains('E')) s += ".0";
        return "(" + s + "f)";
    }
    public static string DoubleConst(double d)
    {
        if (double.IsNaN(d)) return "NAN";
        if (double.IsPositiveInfinity(d)) return "INFINITY";
        if (double.IsNegativeInfinity(d)) return "(-INFINITY)";
        if (d == 0 && double.IsNegative(d)) return "(-0.0)";
        var s = d.ToString("R", CultureInfo.InvariantCulture);
        if (!s.Contains('.') && !s.Contains('E')) s += ".0";
        return "(" + s + ")";
    }

    EntityHandle Tok(Instr ins) => MetadataTokens.EntityHandle(ins.Token);
    TType TypeTok(Instr ins) => TS.DecodeTypeHandle(Mod, Tok(ins), ctx);
}
