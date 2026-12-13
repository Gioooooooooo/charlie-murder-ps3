"""Translate Xenos pixel shader microcode to Cg for the RSX (fp40 profile, PSL1GHT cgcomp).

The output is straight-line code: every Xenos register becomes a `float4 rN`, the previous
scalar result `ps` and the predicate `p0` become floats, and control flow is flattened:

* loops are unrolled: compile-time loop constants (definition table) give the exact count;
  a loop on a runtime loop constant (an int effect parameter) is unrolled to the largest
  count its relative constant reads allow (the CTAB array bound) and iteration k is guarded
  by `k < iN` (uniform float iN = the loop count; start 0 / step 1 assumed, the D3D9 HLSL
  `for` convention);
* conditional execs (bool constant / predicate), predicated instructions and forward `cjmp`s
  become guards: a write under a guard is `x = guard ? new : x` (cgc turns these into
  condition-code writes, no branches);
* the vector and scalar halves of an ALU instruction read the old state into temporaries
  before either writes, as on the Xenos.

Constants: float constants the application sets are `uniform float4 cN` (N = the Xenos
register), pixel-shader bools `uniform float bN` (N = 128 + CTAB index, 0.0 / 1.0), runtime
loop counts `uniform float iN` (N = 16 + CTAB index); literal registers of the container are
emitted as `const float4`. Samplers are `uniform sampler2D tfN : TEXUNITN` (the Xenos fetch
constant = the CTAB sampler register = the RSX texture unit). The interpolated input r0 is
TEXCOORD0 (r0.zw = 0; no shader of this game reads them).

Compile with `cgcomp -f -Wcg,-nofastprecision <in>.fcg <out>.fpo`: cgcomp's default
`-fastprecision` lowers the arithmetic to fp16, which is not accurate enough for texture
coordinate math.

`translate(shader, program, name)` returns (cg_source, metadata dict); the metadata records
which effect parameter feeds which uniform (see docs/CONTENT.md, "Effects on the RSX").
"""
from __future__ import annotations

from . import ucode, xenos_sim
from .xenos_sim import Alu, Fetch

XYZW = "xyzw"
ONE4 = "float4(1.0, 1.0, 1.0, 1.0)"
ZERO4 = "float4(0.0, 0.0, 0.0, 0.0)"


class TranslateError(Exception):
    pass


def _f(x: float) -> str:
    r = repr(float(x))
    if r in ("inf", "-inf", "nan"):
        raise TranslateError(f"non-finite literal {r}")
    if "e" in r or "E" in r:
        return "%.9e" % x
    return r


def _swz(comps) -> str:
    s = "".join(XYZW[c] for c in comps)
    return "" if s == "xyzw" else "." + s


class _Gen:
    def __init__(self, prog, shader, name):
        self.prog = prog
        self.shader = shader
        self.name = name
        self.lines = []
        self.indent = 1
        self.tmp = 0
        self.temps_used = {0}
        self.consts_used = set()      # float constant registers read (static indices)
        self.bools_used = set()
        self.loops_used = {}          # loop id -> max iterations (runtime loops)
        self.samplers_used = set()
        self.exports_used = set()
        self.static_loops = {}
        self.disasm = {}
        self.ctab_float = [(c.register_index, c.register_index + c.register_count, c.name)
                           for c in shader.constants if c.register_set == 2]

    def emit(self, s):
        self.lines.append("  " * self.indent + s)

    def new(self, prefix):
        self.tmp += 1
        return f"{prefix}{self.tmp}"

    # operands -------------------------------------------------------------------------------
    def _reg_name(self, op, aL):
        if op.temp:
            if op.rel and aL is None:
                raise TranslateError("aL-relative temp outside a loop")
            idx = op.reg + (aL if op.rel else 0)
            self.temps_used.add(idx)
            return f"r{idx}"
        if op.rel == 2:
            raise TranslateError("a0-relative constant addressing is not supported")
        if op.rel:
            if aL is None:
                raise TranslateError("aL-relative constant outside a loop")
            idx = op.reg + aL
        else:
            idx = op.reg
        if not 0 <= idx < 256:
            raise TranslateError(f"constant index c{idx} out of range")
        self.consts_used.add(idx)
        return f"c{idx}"

    def vec_operand(self, op, aL):
        e = self._reg_name(op, aL) + _swz(op.comps)
        if op.abs:
            e = f"abs({e})"
        if op.neg:
            e = f"(-{e})"
        return e

    def scalar_operand(self, op, aL, lane):
        e = self._reg_name(op, aL) + "." + XYZW[op.comps[lane]]
        if op.abs:
            e = f"abs({e})"
        if op.neg:
            e = f"(-{e})"
        return e

    # conditional assignment -----------------------------------------------------------------
    def assign(self, target, comps, value, cond):
        if not comps:
            return
        m = "".join(XYZW[c] for c in comps)
        if cond is None:
            self.emit(f"{target}.{m} = {value}.{m};")
        else:
            self.emit(f"{target}.{m} = {cond} ? {value}.{m} : {target}.{m};")

    def assign_scalar(self, target, value, cond):
        if cond is None:
            self.emit(f"{target} = {value};")
        else:
            self.emit(f"{target} = {cond} ? {value} : {target};")

    @staticmethod
    def and_cond(a, b):
        if a is None:
            return b
        if b is None:
            return a
        return f"({a} && {b})"

    def _rep(self, scalar_expr):
        t = self.new("t")
        self.emit(f"float {t} = {scalar_expr};")
        return f"float4({t}, {t}, {t}, {t})"

    # instructions -----------------------------------------------------------------------------
    def vector_expr(self, ins, aL):
        name, n = ucode.VECTOR_OPS[ins.vop]
        A = self.vec_operand(ins.srcs[0], aL)
        B = self.vec_operand(ins.srcs[1], aL) if n >= 2 else None
        C = self.vec_operand(ins.srcs[2], aL) if n >= 3 else None
        simple = {
            "add": f"({A} + {B})", "mul": f"({A} * {B})", "max": f"max({A}, {B})",
            "min": f"min({A}, {B})", "frc": f"frac({A})", "floor": f"floor({A})",
            "trunc": f"(sign({A}) * floor(abs({A})))", "mad": f"({A} * {B} + {C})",
        }
        if name in simple:
            return simple[name], None
        cmp = {"seq": "==", "sgt": ">", "sge": ">=", "sne": "!="}
        if name in cmp:
            return f"(({A}) {cmp[name]} ({B}) ? {ONE4} : {ZERO4})", None
        cnd = {"cndeq": "==", "cndge": ">=", "cndgt": ">"}
        if name in cnd:
            return f"(({A}) {cnd[name]} {ZERO4} ? ({B}) : ({C}))", None
        if name == "dp4":
            return self._rep(f"dot({A}, {B})"), None
        if name == "dp3":
            return self._rep(f"dot(({A}).xyz, ({B}).xyz)"), None
        if name == "dp2add":
            return self._rep(f"(dot(({A}).xy, ({B}).xy) + ({C}).x)"), None
        if name == "max4":
            return self._rep(f"max(max(({A}).x, ({A}).y), max(({A}).z, ({A}).w))"), None
        push = {"setp_eq_push": "==", "setp_ne_push": "!=", "setp_gt_push": ">", "setp_ge_push": ">="}
        if name in push:
            o = push[name]
            newp = f"((({A}).w == 0.0 && ({B}).w {o} 0.0) ? 1.0 : 0.0)"
            return self._rep(f"((({A}).x == 0.0 && ({B}).x {o} 0.0) ? 0.0 : ({A}).x + 1.0)"), newp
        raise TranslateError(f"vector op {name} is not supported by the translator")

    def scalar_expr(self, ins, aL):
        name, n = ucode.SCALAR_OPS[ins.sop]
        if n == "c":
            creg, ccomp, neg, cabs = ins.sc_const
            self.consts_used.add(creg)
            treg, tcomp, _ = ins.sc_temp
            self.temps_used.add(treg)
            c = f"c{creg}.{XYZW[ccomp]}"
            if cabs:
                c = f"abs({c})"
            t = f"r{treg}.{XYZW[tcomp]}"
            if neg:
                c, t = f"(-{c})", f"(-{t})"
            op = {"mulsc0": "*", "mulsc1": "*", "addsc0": "+", "addsc1": "+", "subsc0": "-", "subsc1": "-"}[name]
            return f"({c} {op} {t})", None
        if n == 0:
            a = b = None
        else:
            a = self.scalar_operand(ins.srcs[2], aL, 3)
            b = self.scalar_operand(ins.srcs[2], aL, 0)
        simple = {
            "adds": f"({a} + {b})", "adds_prev": f"({a} + ps)", "muls": f"({a} * {b})",
            "muls_prev": f"({a} * ps)", "maxs": f"max({a}, {b})", "mins": f"min({a}, {b})",
            "frcs": f"frac({a})", "floors": f"floor({a})", "truncs": f"(sign({a}) * floor(abs({a})))",
            "exp": f"exp2({a})", "log": f"log2({a})", "logc": f"log2({a})",
            "rcp": f"(1.0 / {a})", "rcpc": f"(1.0 / {a})", "rcpf": f"(1.0 / {a})",
            "rsq": f"rsqrt({a})", "rsqc": f"rsqrt({a})", "rsqf": f"rsqrt({a})",
            "subs": f"({a} - {b})", "subs_prev": f"({a} - ps)", "sqrt": f"sqrt({a})",
            "sin": f"sin({a})", "cos": f"cos({a})", "retain_prev": "ps",
            "seqs": f"({a} == 0.0 ? 1.0 : 0.0)", "sgts": f"({a} > 0.0 ? 1.0 : 0.0)",
            "sges": f"({a} >= 0.0 ? 1.0 : 0.0)", "snes": f"({a} != 0.0 ? 1.0 : 0.0)",
        }
        if name in simple:
            return simple[name], None
        setp = {"setp_eq": "==", "setp_ne": "!=", "setp_gt": ">", "setp_ge": ">="}
        if name in setp:
            o = setp[name]
            return f"({a} {o} 0.0 ? 0.0 : 1.0)", f"({a} {o} 0.0 ? 1.0 : 0.0)"
        if name == "setp_inv":
            return f"({a} == 1.0 ? 0.0 : ({a} == 0.0 ? 1.0 : {a}))", f"({a} == 1.0 ? 1.0 : 0.0)"
        if name == "setp_pop":
            return f"({a} - 1.0 <= 0.0 ? 0.0 : {a} - 1.0)", f"({a} - 1.0 <= 0.0 ? 1.0 : 0.0)"
        if name == "setp_clr":
            return "3.402823466e+38", "0.0"
        if name == "setp_rstr":
            return f"{a}", f"({a} == 0.0 ? 1.0 : 0.0)"
        raise TranslateError(f"scalar op {name} is not supported by the translator")

    def alu(self, ins, guard, aL):
        self.emit(f"// {ins.slot}: " + " | ".join(self.disasm.get(ins.slot, [])))
        cond = guard
        if ins.predicated:
            cond = self.and_cond(guard, "(p0 != 0.0)" if ins.pred_cond else "(p0 == 0.0)")
        self.emit("{")
        self.indent += 1
        v = s = vp = sp = None
        if ins.vector_used:
            ve, vp = self.vector_expr(ins, aL)
            if ins.vclamp:
                ve = f"saturate({ve})"
            v = self.new("v")
            self.emit(f"float4 {v} = {ve};")
        if ins.scalar_used:
            se, sp = self.scalar_expr(ins, aL)
            if ins.sclamp:
                se = f"saturate({se})"
            s = self.new("s")
            self.emit(f"float {s} = {se};")
        for pe in (vp, sp):
            if pe is not None:
                self.assign_scalar("p0", pe, cond)
        if s is not None:
            self.assign_scalar("ps", s, cond)
        if ins.export:
            o = f"o{ins.vdst}"
            self.exports_used.add(ins.vdst)
            vm = ins.vmask & ~ins.smask
            sm = ins.smask & ~ins.vmask
            one = ins.vmask & ins.smask
            if v is not None:
                self.assign(o, [i for i in range(4) if vm >> i & 1], v, cond)
            if s is not None:
                self.assign(o, [i for i in range(4) if sm >> i & 1], f"float4({s}, {s}, {s}, {s})", cond)
            if one:
                self.assign(o, [i for i in range(4) if one >> i & 1], ONE4, cond)
            if ins.sdst_rel:
                zero = 0b1111 & ~(ins.vmask | ins.smask)
                self.assign(o, [i for i in range(4) if zero >> i & 1], ZERO4, cond)
        else:
            if v is not None and ins.vmask:
                if ins.vdst_rel:
                    raise TranslateError("relative destination registers are not supported")
                self.temps_used.add(ins.vdst)
                self.assign(f"r{ins.vdst}", [i for i in range(4) if ins.vmask >> i & 1], v, cond)
            if s is not None and ins.smask:
                if ins.sdst_rel:
                    raise TranslateError("relative destination registers are not supported")
                self.temps_used.add(ins.sdst)
                self.assign(f"r{ins.sdst}", [i for i in range(4) if ins.smask >> i & 1],
                            f"float4({s}, {s}, {s}, {s})", cond)
        self.indent -= 1
        self.emit("}")

    def fetch(self, f, guard, aL):
        self.emit(f"// {f.slot}: " + " | ".join(self.disasm.get(f.slot, [])))
        if f.op != 1:
            raise TranslateError(f"fetch opcode {f.op} is not supported")
        if f.denorm or f.lod_bias or any(f.offsets) or f.dim != 1:
            raise TranslateError("only normalized 2D tfetch without bias/offsets is supported")
        if f.src_rel or f.dst_rel:
            raise TranslateError("relative fetch registers are not supported")
        cond = guard
        if f.predicated:
            cond = self.and_cond(guard, "(p0 != 0.0)" if f.pred_cond else "(p0 == 0.0)")
        self.temps_used.update((f.src, f.dst))
        self.samplers_used.add(f.const)
        t = self.new("f")
        coord = f"r{f.src}." + "".join(XYZW[c] for c in f.src_comps[:2])
        self.emit(f"float4 {t} = tex2D(tf{f.const}, {coord});")
        full = ["0.0"] * 4
        comps = []
        for i, sel in enumerate(f.dst_sel):
            if sel == 7:
                continue
            if sel < 4:
                full[i] = f"{t}.{XYZW[sel]}"
            elif sel == 4:
                full[i] = "0.0"
            elif sel == 5:
                full[i] = "1.0"
            else:
                raise TranslateError(f"fetch destination selector {sel}")
            comps.append(i)
        if comps:
            d = self.new("d")
            self.emit(f"float4 {d} = float4({', '.join(full)});")
            self.assign(f"r{f.dst}", comps, d, cond)

    # control flow -----------------------------------------------------------------------------
    def _matching_end(self, start):
        depth = 0
        cf = self.prog.cf
        for j in range(start, len(cf)):
            if cf[j].opcode == 7:
                depth += 1
            elif cf[j].opcode == 8:
                depth -= 1
                if depth == 0:
                    return j
        raise TranslateError(f"loop at cf{start} has no end")

    def _loop_bound(self, lo, hi):
        """Max iterations of a runtime loop over cf[lo:hi]: every aL-relative constant read
        must stay inside the CTAB float range that contains its base register."""
        bound = None
        for j in range(lo, hi):
            c = self.prog.cf[j]
            if c.opcode not in ucode.CF_EXEC:
                continue
            for ins in self.prog.exec_slots(c):
                if not isinstance(ins, Alu):
                    continue
                for op in ins.srcs:
                    if not op.temp and op.rel == 1:
                        for a, b, _n in self.ctab_float:
                            if a <= op.reg < b:
                                k = b - op.reg
                                bound = k if bound is None else min(bound, k)
        if bound is None:
            raise TranslateError("runtime loop without relative constant reads: no iteration bound")
        return bound

    def region(self, lo, hi, guard, aL):
        """Generate cf[lo:hi] under guard (None or a condition expression)."""
        cf = self.prog.cf
        pc = lo
        while pc < hi:
            c = cf[pc]
            op = c.opcode
            if op in ucode.CF_EXEC:
                g = guard
                if op in (3, 4, 13, 14):
                    b = c.bool_address
                    self.bools_used.add(b)
                    g = self.and_cond(guard, f"(b{b} != 0.0)" if c.condition else f"(b{b} == 0.0)")
                elif op in (5, 6):
                    e = self.new("e")
                    self.emit(f"float {e} = p0;")
                    g = self.and_cond(guard, f"({e} != 0.0)" if c.condition else f"({e} == 0.0)")
                if g is not None and g != guard:
                    gv = self.new("g")
                    self.emit(f"float {gv} = {g} ? 1.0 : 0.0;")
                    g = f"({gv} != 0.0)"
                self.emit(f"// cf{pc}: {c.text(self.prog.kind)}")
                for ins in self.prog.exec_slots(c):
                    if isinstance(ins, Fetch):
                        self.fetch(ins, g, aL)
                    else:
                        self.alu(ins, g, aL)
                if op in ucode.CF_END:
                    if guard is not None or op != 2 or pc != len(cf) - 1:
                        raise TranslateError("conditional or early program end is not supported")
                    return
                pc += 1
            elif op == 7:
                end = self._matching_end(pc)
                lid = c.loop_id
                if lid in self.prog.loop_consts:
                    count, start, step = self.prog.loop_consts[lid]
                    self.static_loops[lid] = (count, start, step)
                    self.emit(f"// cf{pc}: loop i{lid} (compile-time count {count}), unrolled")
                    for k in range(count):
                        self.emit(f"// iteration {k}")
                        self.region(pc + 1, end, guard, start + k * step)
                else:
                    n = self._loop_bound(pc + 1, end)
                    self.loops_used[lid] = n
                    self.emit(f"// cf{pc}: loop i{lid} (runtime count, at most {n}), unrolled")
                    for k in range(n):
                        gv = self.new("g")
                        self.emit(f"float {gv} = {self.and_cond(guard, f'({k}.0 < i{lid})')} ? 1.0 : 0.0;")
                        self.region(pc + 1, end, f"({gv} != 0.0)", k)
                pc = end + 1
            elif op == 8:
                raise TranslateError(f"unmatched endloop at cf{pc}")
            elif op == 11:
                tgt = c.address
                if not pc < tgt <= hi:
                    raise TranslateError(f"cjmp at cf{pc} to cf{tgt} leaves its region")
                uncond = (c.lo >> 13) & 1
                pred = (c.lo >> 14) & 1
                self.emit(f"// cf{pc}: {c.text(self.prog.kind)}")
                if uncond:
                    pc = tgt
                    continue
                if pred:
                    j = self.new("j")
                    self.emit(f"float {j} = p0;")
                    taken = f"({j} != 0.0)" if c.condition else f"({j} == 0.0)"
                else:
                    self.bools_used.add(c.bool_address)
                    b = c.bool_address
                    taken = f"(b{b} != 0.0)" if c.condition else f"(b{b} == 0.0)"
                gv = self.new("g")
                self.emit(f"float {gv} = {self.and_cond(guard, f'!{taken}')} ? 1.0 : 0.0;")
                self.region(pc + 1, tgt, f"({gv} != 0.0)", aL)
                pc = tgt
            elif op in (9, 10):
                raise TranslateError("call/return are not supported")
            else:  # nop, alloc, vfetch_end
                pc += 1

    def run(self):
        dis = ucode.disassemble(self.shader.dwords(), self.prog.kind)
        last = None
        for ln in dis.lines:
            s = ln.strip()
            head = s.split(None, 1)
            if head and head[0].isdigit():
                last = int(head[0])
                self.disasm[last] = [head[1]] if len(head) > 1 else []
            elif s.startswith("+ ") and last is not None:
                self.disasm[last].append(s)
        start = len(self.lines)
        self.region(0, len(self.prog.cf), None, None)
        body = self.lines[start:]
        del self.lines[start:]
        return body


def translate(shader, program=None, name: str = "effect"):
    """Cg source and metadata for one Xenos pixel shader (effect.XenosShader)."""
    if shader.kind != "ps":
        raise TranslateError("only pixel shaders are translated (the game has no vertex shaders)")
    prog = program or xenos_sim.build_program(shader)
    g = _Gen(prog, shader, name)
    body = g.run()
    lits = prog.literals
    uniforms_c = sorted(c for c in g.consts_used if c not in lits)
    lit_used = sorted(c for c in g.consts_used if c in lits)
    params = []
    cmap, bmap, imap, smap = {}, {}, {}, {}
    for c in shader.constants:
        params.append({"name": c.name, "register_set": ["bool", "int4", "float4", "sampler"][c.register_set],
                       "register": c.register_index, "count": c.register_count,
                       "rows": c.rows, "columns": c.columns, "elements": c.elements})
        for k in range(c.register_count):
            if c.register_set == 2:
                cmap[f"c{c.register_index + k}"] = {"param": c.name, "element": k}
            elif c.register_set == 0:
                bmap[f"b{128 + c.register_index + k}"] = {"param": c.name, "element": k}
            elif c.register_set == 1:
                imap[f"i{16 + c.register_index + k}"] = {"param": c.name, "element": k}
            elif c.register_set == 3:
                smap[f"tf{c.register_index + k}"] = {"param": c.name, "texunit": c.register_index + k}
    unknown = [f"c{c}" for c in uniforms_c if f"c{c}" not in cmap]
    if unknown:
        raise TranslateError(f"constants read but not in the CTAB or literals: {unknown}")
    exports = sorted(g.exports_used)
    if exports != [0]:
        raise TranslateError(f"exports {exports}: only oC0 is supported")
    out = [f"/* {name}: generated by content/xenos2cg.py from Xenos ps_3_0 microcode.",
           "   Compile: cgcomp -f -Wcg,-nofastprecision <this>.fcg <out>.fpo */"]
    args = ["float2 uv : TEXCOORD0"]
    args += [f"uniform sampler2D tf{t} : TEXUNIT{t}" for t in sorted(g.samplers_used)]
    args += [f"uniform float4 c{c}" for c in uniforms_c]
    args += [f"uniform float b{b}" for b in sorted(g.bools_used)]
    args += [f"uniform float i{lid}" for lid in sorted(g.loops_used)]
    args.append("out float4 oC0 : COLOR")
    out.append("void main(" + ",\n          ".join(args) + ")")
    out.append("{")
    for c in lit_used:
        out.append(f"  const float4 c{c} = float4({', '.join(_f(x) for x in lits[c])});")
    for r in sorted(g.temps_used):
        init = "float4(uv, 0.0, 0.0)" if r == 0 else ZERO4
        out.append(f"  float4 r{r} = {init};")
    out.append("  float ps = 0.0;")
    out.append("  float p0 = 0.0;")
    out.append(f"  float4 o0 = {ZERO4};")
    out += body
    out.append("  oC0 = o0;")
    out.append("}")
    meta = {
        "name": name, "kind": "ps", "target": shader.ctab_target,
        "inputs": {"TEXCOORD0": "r0.xy"},
        "uniforms": {f"c{c}": cmap[f"c{c}"] for c in uniforms_c},
        "bools": {f"b{b}": bmap.get(f"b{b}") for b in sorted(g.bools_used)},
        "loops": {f"i{lid}": dict(imap.get(f"i{lid}", {}), max_iterations=n)
                  for lid, n in sorted(g.loops_used.items())},
        "samplers": {f"tf{t}": smap.get(f"tf{t}", {"texunit": t}) for t in sorted(g.samplers_used)},
        "literals": {f"c{c}": list(lits[c]) for c in lit_used},
        "static_loops": {f"i{k}": list(v) for k, v in g.static_loops.items()},
        "parameters": params,
    }
    return "\n".join(out) + "\n", meta
