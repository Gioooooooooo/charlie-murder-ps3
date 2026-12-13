"""Reference interpreter for Xenos (Xbox 360 GPU) pixel shader microcode.

Executes the decoded program (ucode.py) for one pixel at a time, in Python doubles, so the
expected output of a shader can be computed for any inputs, constants and textures. It is
the reference that the RSX translation (xenos2cg.py) is checked against, and its semantics
are themselves checked against the PC build's ps_2_0 code of the same effects
(d3d9ps.py, tests/content/test_shader_translation.py).

Semantics implemented (names as in ucode.py; "a"/"b" of a scalar operand are the
components selected by the swizzle's lane 3 and lane 0, as Xenia's ucode.h describes them):

* vector ops: all 30 of ucode.VECTOR_OPS except cube/dst/maxa (not needed here; they raise);
  setp_{eq,ne,gt,ge}_push: p0 = (src1.w == 0 && src2.w OP 0), dest = (src1.x == 0 &&
  src2.x OP 0) ? 0 : src1.x + 1 (the predicate-stack counter the compiler uses for nested ifs).
* scalar ops: all of ucode.SCALAR_OPS except maxas/maxasf/kills_one/op41;
  setp_{eq,ne,gt,ge}: p0 = (a OP 0), dest = p0 ? 0 : 1; setp_inv: a == 1 -> (0, p0 = 1) else
  (a == 0 ? 1 : a, p0 = 0); setp_pop: a - 1 <= 0 -> (0, p0 = 1) else (a - 1, p0 = 0);
  *_prev read the previous scalar result ps (updated by every executed scalar op, also with an
  empty write mask; retain_prev leaves it); mulsc/addsc/subsc: constant c[src3].(lane 3) OP
  temp r[(op & 1) | (swiz & 0x3C) | (src3_sel << 1)].(lane 0), the src3 negate applying to
  both parts.
* writes: vector and scalar ops read the old register state, then write; _sat clamps to
  [0, 1]; exports: vector components = vmask & ~smask, scalar = smask & ~vmask, both -> 1.0.
* control flow: exec/exece, cexec/cexece and cexec_pred_clean (bool constant), cexec_pred
  (p0, condition evaluated when the exec starts), loop/endloop with loop constants
  (count, start, step), cjmp, alloc and nop. An *_end exec ends the program.
* fetch: tfetch1D/2D with normalized coordinates, destination swizzle (0-3 xyzw, 4 = 0.0,
  5 = 1.0, 7 = keep), predication; the texture lookup itself is a callback.

Unwritten registers start as NaN so that a read of an undefined value shows up in the output.
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field

from . import ucode

NAN = float("nan")
FLT_MAX = 3.4028234663852886e38


class SimError(Exception):
    pass


def _sat(x):
    return 0.0 if x < 0.0 else 1.0 if x > 1.0 else x  # NaN -> NaN stays (comparisons false)


def _frac(x):
    return x - math.floor(x)


def _trunc(x):
    return float(math.trunc(x))


def _rcp(x):
    if x == 0.0:
        return math.copysign(math.inf, x)
    return 1.0 / x


def _rsq(x):
    if x == 0.0:
        return math.inf
    if x < 0.0:
        return NAN
    return 1.0 / math.sqrt(x)


def _log2(x):
    if x == 0.0:
        return -math.inf
    if x < 0.0:
        return NAN
    return math.log2(x)


def _exp2(x):
    try:
        return 2.0 ** x
    except OverflowError:
        return math.inf


def _sin(x):
    return math.sin(x) if math.isfinite(x) else NAN


def _cos(x):
    return math.cos(x) if math.isfinite(x) else NAN


# ---------------------------------------------------------------------------------------------
# decoded instructions
# ---------------------------------------------------------------------------------------------

@dataclass
class Operand:
    temp: bool          # True: temporary register, False: float constant
    reg: int
    rel: int            # temps: 1 = +aL; constants: 1 = +aL, 2 = +a0
    abs: bool
    neg: bool
    comps: list         # 4 component indices (relative swizzle resolved)


@dataclass
class Alu:
    slot: int
    vop: int
    sop: int
    vdst: int
    vdst_rel: bool
    sdst: int
    sdst_rel: bool
    export: bool
    vmask: int
    smask: int
    vclamp: bool
    sclamp: bool
    predicated: bool
    pred_cond: bool
    srcs: list          # [Operand for src1, src2, src3]
    sc_const: tuple | None = None   # (reg, comp, neg, abs) for mulsc/addsc/subsc
    sc_temp: tuple | None = None    # (reg, comp, neg)

    @property
    def vname(self):
        return ucode.VECTOR_OPS[self.vop][0]

    @property
    def sname(self):
        return ucode.SCALAR_OPS[self.sop][0]

    @property
    def vector_used(self):
        """True if the vector op has any effect (write, export, predicate or kill)."""
        n = self.vname
        return bool(self.vmask) or (self.export and bool(self.vmask & self.smask)) or n.startswith(("setp", "kill"))

    @property
    def scalar_used(self):
        return self.sop != ucode.SCALAR_RETAIN_PREV or bool(self.smask)


@dataclass
class Fetch:
    slot: int
    op: int
    src: int
    src_rel: bool
    dst: int
    dst_rel: bool
    const: int
    denorm: bool
    src_comps: list     # absolute component indices (3)
    dst_sel: list       # per destination component: 0-3 xyzw, 4 = 0.0, 5 = 1.0, 7 = keep
    dim: int
    predicated: bool
    pred_cond: bool
    lod_bias: int
    offsets: tuple


def decode_alu(slot, w) -> Alu:
    a = ucode.AluInstr(*w)
    # relative constant addressing per constant operand (first / second constant read):
    # address_absolute = 1 -> relative to a0, else relative to the loop index aL
    mode = 2 if a.address_absolute else 1
    rel_flags = (mode if a.const_0_rel_abs else 0, mode if a.const_1_rel_abs else 0)
    srcs = []
    cslot = 0
    for i in (1, 2, 3):
        reg = a.src_reg(i)
        comps = ucode.alu_swizzle(a.src_swiz(i))
        if a.src_sel(i):
            srcs.append(Operand(True, reg & 0x3F, 1 if reg & 0x40 else 0, bool(reg & 0x80), bool(a.src_negate(i)), comps))
        else:
            rel = rel_flags[cslot] if cslot < 2 else 0
            cslot += 1
            srcs.append(Operand(False, reg, rel, bool(a.abs_constants), bool(a.src_negate(i)), comps))
    ins = Alu(slot, a.vector_opc, a.scalar_opc, a.vector_dest, bool(a.vector_dest_rel),
              a.scalar_dest, bool(a.scalar_dest_rel), bool(a.export_data), a.vector_write_mask,
              a.scalar_write_mask, bool(a.vector_clamp), bool(a.scalar_clamp),
              bool(a.is_predicated), bool(a.pred_condition), srcs)
    if a.vector_opc >= len(ucode.VECTOR_OPS) or a.scalar_opc >= len(ucode.SCALAR_OPS):
        raise SimError(f"slot {slot}: unknown ALU opcode")
    if ucode.SCALAR_OPS[a.scalar_opc][1] == "c":
        sw = a.src_swiz(3)
        treg = (a.scalar_opc & 1) | (sw & 0x3C) | (a.src_sel(3) << 1)
        neg = bool(a.src_negate(3))
        ins.sc_const = (a.src_reg(3), ((sw >> 6) + 3) & 3, neg, bool(a.abs_constants))
        ins.sc_temp = (treg, sw & 3, neg)
    return ins


def decode_fetch(slot, w) -> Fetch:
    w0, w1, w2 = w

    def sgn(v, bits):
        return v - (1 << bits) if v >> (bits - 1) & 1 else v

    return Fetch(slot, w0 & 0x1F, (w0 >> 5) & 0x3F, bool((w0 >> 11) & 1), (w0 >> 12) & 0x3F,
                 bool((w0 >> 18) & 1), (w0 >> 20) & 0x1F, bool((w0 >> 25) & 1),
                 [(w0 >> (26 + 2 * i)) & 3 for i in range(3)],
                 [(w1 >> (3 * i)) & 7 for i in range(4)], (w2 >> 14) & 3,
                 bool((w1 >> 31) & 1), bool((w2 >> 31) & 1), sgn((w2 >> 2) & 0x7F, 7),
                 (sgn((w2 >> 16) & 0x1F, 5), sgn((w2 >> 21) & 0x1F, 5), sgn((w2 >> 26) & 0x1F, 5)))


@dataclass
class Program:
    """A decoded Xenos program: CF list plus decoded ALU/fetch slots and constant data."""
    kind: str
    cf: list
    slots: dict                     # slot index -> Alu | Fetch
    literals: dict                  # float constant register -> (x, y, z, w)
    loop_consts: dict               # loop constant index -> (count, start, step), from the
                                    # container (compile-time loop counts)
    ctab: list = field(default_factory=list)

    def exec_slots(self, c):
        for j in range(c.count):
            yield self.slots[c.address + j]


def loop_constants(shader) -> dict:
    """Loop constant values from the container's definition table (int part).

    The table's int range, when present, is `u32 0x239C0001, u32 value`; the game's three
    looping shaders all loop on i31 and the value's low byte is the iteration count (7, 7, 6,
    matching the PC build's unrolled loops). Xenos loop constants are packed as
    count | start << 8 | step << 16 (signed step); we decode the value that way and assign it
    to every loop constant index the program uses."""
    d = shader.definitions
    if len(d) >= 10 and d[2] >= 1:
        v = d[9]
        step = (v >> 16) & 0xFF
        step = step - 256 if step & 0x80 else step
        return {"*": (v & 0xFF, (v >> 8) & 0xFF, step)}
    return {}


def build_program(shader) -> Program:
    """Decode a effect.XenosShader into a Program."""
    dw = shader.dwords()
    dis = ucode.disassemble(dw, shader.kind)
    if dis.unknown:
        raise SimError("; ".join(dis.unknown))
    slots = {}
    for c in dis.cf:
        if c.opcode not in ucode.CF_EXEC:
            continue
        for j in range(c.count):
            a = c.address + j
            w = dw[3 * a:3 * a + 3]
            if (c.sequence >> (2 * j)) & 1:
                slots[a] = decode_fetch(a, w)
            else:
                slots[a] = decode_alu(a, w)
    lc = loop_constants(shader)
    loops = {}
    # a compile-time loop constant (definition table) belongs to the loop registers that no
    # CTAB int parameter claims (pixel shader int4 i<n> = loop constant 16 + n)
    base = 16 if shader.kind == "ps" else 0
    claimed = {base + c.register_index + k for c in shader.constants if c.register_set == 1
               for k in range(c.register_count)}
    for c in dis.cf:
        if c.opcode in (7, 8) and c.loop_id not in claimed and "*" in lc:
            loops[c.loop_id] = lc["*"]
    return Program(shader.kind, dis.cf, slots, shader.literal_registers(), loops, shader.constants)


# ---------------------------------------------------------------------------------------------
# interpreter
# ---------------------------------------------------------------------------------------------

class PixelState:
    __slots__ = ("r", "p0", "ps", "aL", "exports", "killed")

    def __init__(self):
        self.r = [[NAN, NAN, NAN, NAN] for _ in range(64)]
        self.p0 = False
        self.ps = 0.0
        self.aL = 0
        self.exports = {}
        self.killed = False


def _vec_op(name, a, b, c, st):
    if name == "add":
        return [a[i] + b[i] for i in range(4)]
    if name == "mul":
        return [a[i] * b[i] for i in range(4)]
    if name == "max":
        return [a[i] if a[i] >= b[i] else b[i] for i in range(4)]
    if name == "min":
        return [a[i] if a[i] < b[i] else b[i] for i in range(4)]
    if name == "seq":
        return [1.0 if a[i] == b[i] else 0.0 for i in range(4)]
    if name == "sgt":
        return [1.0 if a[i] > b[i] else 0.0 for i in range(4)]
    if name == "sge":
        return [1.0 if a[i] >= b[i] else 0.0 for i in range(4)]
    if name == "sne":
        return [1.0 if a[i] != b[i] else 0.0 for i in range(4)]
    if name == "frc":
        return [_frac(x) for x in a]
    if name == "trunc":
        return [_trunc(x) for x in a]
    if name == "floor":
        return [float(math.floor(x)) for x in a]
    if name == "mad":
        return [a[i] * b[i] + c[i] for i in range(4)]
    if name == "cndeq":
        return [b[i] if a[i] == 0.0 else c[i] for i in range(4)]
    if name == "cndge":
        return [b[i] if a[i] >= 0.0 else c[i] for i in range(4)]
    if name == "cndgt":
        return [b[i] if a[i] > 0.0 else c[i] for i in range(4)]
    if name == "dp4":
        v = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3]
        return [v] * 4
    if name == "dp3":
        v = a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
        return [v] * 4
    if name == "dp2add":
        v = a[0] * b[0] + a[1] * b[1] + c[0]
        return [v] * 4
    if name == "max4":
        return [max(a)] * 4
    if name.startswith("setp_"):
        cmp = {"setp_eq_push": lambda x: x == 0.0, "setp_ne_push": lambda x: x != 0.0,
               "setp_gt_push": lambda x: x > 0.0, "setp_ge_push": lambda x: x >= 0.0}[name]
        st.p0 = a[3] == 0.0 and cmp(b[3])
        v = 0.0 if (a[0] == 0.0 and cmp(b[0])) else a[0] + 1.0
        return [v] * 4
    if name.startswith("kill_"):
        cmp = {"kill_eq": lambda x, y: x == y, "kill_gt": lambda x, y: x > y,
               "kill_ge": lambda x, y: x >= y, "kill_ne": lambda x, y: x != y}[name]
        hit = any(cmp(a[i], b[i]) for i in range(4))
        if hit:
            st.killed = True
        return [1.0 if hit else 0.0] * 4
    raise SimError(f"vector op {name} not implemented")


def _scalar_op(name, a, b, st, cval=0.0, tval=0.0):
    ps = st.ps
    if name == "adds":
        return a + b
    if name == "adds_prev":
        return a + ps
    if name == "muls":
        return a * b
    if name == "muls_prev":
        return a * ps
    if name == "muls_prev2":
        if ps == -FLT_MAX or not math.isfinite(ps) or not math.isfinite(b) or b <= 0.0:
            return -FLT_MAX
        return a * ps
    if name == "maxs":
        return a if a >= b else b
    if name == "mins":
        return a if a < b else b
    if name == "seqs":
        return 1.0 if a == 0.0 else 0.0
    if name == "sgts":
        return 1.0 if a > 0.0 else 0.0
    if name == "sges":
        return 1.0 if a >= 0.0 else 0.0
    if name == "snes":
        return 1.0 if a != 0.0 else 0.0
    if name == "frcs":
        return _frac(a)
    if name == "truncs":
        return _trunc(a)
    if name == "floors":
        return float(math.floor(a))
    if name == "exp":
        return _exp2(a)
    if name == "logc":
        v = _log2(a)
        return -FLT_MAX if v == -math.inf else v
    if name == "log":
        return _log2(a)
    if name == "rcpc":
        v = _rcp(a)
        return max(-FLT_MAX, min(FLT_MAX, v))
    if name == "rcpf":
        v = _rcp(a)
        return 0.0 if math.isinf(v) else v
    if name == "rcp":
        return _rcp(a)
    if name == "rsqc":
        v = _rsq(a)
        return max(-FLT_MAX, min(FLT_MAX, v))
    if name == "rsqf":
        v = _rsq(a)
        return 0.0 if math.isinf(v) else v
    if name == "rsq":
        return _rsq(a)
    if name == "subs":
        return a - b
    if name == "subs_prev":
        return a - ps
    if name in ("setp_eq", "setp_ne", "setp_gt", "setp_ge"):
        p = {"setp_eq": a == 0.0, "setp_ne": a != 0.0, "setp_gt": a > 0.0, "setp_ge": a >= 0.0}[name]
        st.p0 = p
        return 0.0 if p else 1.0
    if name == "setp_inv":
        if a == 1.0:
            st.p0 = True
            return 0.0
        st.p0 = False
        return 1.0 if a == 0.0 else a
    if name == "setp_pop":
        if a - 1.0 <= 0.0:
            st.p0 = True
            return 0.0
        st.p0 = False
        return a - 1.0
    if name == "setp_clr":
        st.p0 = False
        return FLT_MAX
    if name == "setp_rstr":
        st.p0 = a == 0.0
        return a
    if name.startswith("kills_"):
        hit = {"kills_eq": a == 0.0, "kills_gt": a > 0.0, "kills_ge": a >= 0.0, "kills_ne": a != 0.0}[name]
        if hit:
            st.killed = True
        return 1.0 if hit else 0.0
    if name == "sqrt":
        return math.sqrt(a) if a >= 0.0 else NAN
    if name in ("mulsc0", "mulsc1"):
        return cval * tval
    if name in ("addsc0", "addsc1"):
        return cval + tval
    if name in ("subsc0", "subsc1"):
        return cval - tval
    if name == "sin":
        return _sin(a)
    if name == "cos":
        return _cos(a)
    if name == "retain_prev":
        return ps
    raise SimError(f"scalar op {name} not implemented")


class Interpreter:
    """Runs a Program for single pixels.

    consts: {register: (x, y, z, w)} float constants set by the application (literals of the
    program are added on top); bools: {index: bool}; sampler(fetch_const, u, v) -> RGBA floats.
    """

    def __init__(self, prog: Program, consts: dict, bools: dict, sampler, loops=None):
        self.prog = prog
        self.loops = dict(prog.loop_consts)
        self.loops.update(loops or {})
        self.c = [[0.0, 0.0, 0.0, 0.0] for _ in range(256)]
        for k, v in consts.items():
            self.c[k] = list(v)
        for k, v in prog.literals.items():
            self.c[k] = list(v)
        self.b = bools
        self.sampler = sampler

    # operand fetch --------------------------------------------------------------------------
    def _read(self, op: Operand, st: PixelState):
        if op.temp:
            src = st.r[op.reg + (st.aL if op.rel else 0)]
        else:
            if op.rel == 2:
                raise SimError("a0-relative constant addressing is not implemented")
            src = self.c[op.reg + (st.aL if op.rel else 0)]
        v = [src[k] for k in op.comps]
        if op.abs:
            v = [abs(x) for x in v]
        if op.neg:
            v = [-x for x in v]
        return v

    def _alu(self, ins: Alu, st: PixelState):
        if ins.predicated and st.p0 != ins.pred_cond:
            return
        vname = ins.vname
        vres = None
        if ins.vector_used:
            n = ucode.VECTOR_OPS[ins.vop][1]
            a = self._read(ins.srcs[0], st)
            b = self._read(ins.srcs[1], st) if n >= 2 else None
            c = self._read(ins.srcs[2], st) if n >= 3 else None
            vres = _vec_op(vname, a, b, c, st)
            if ins.vclamp:
                vres = [_sat(x) for x in vres]
        sres = None
        if ins.scalar_used:
            sname = ins.sname
            if ins.sc_const is not None:
                creg, ccomp, neg, cabs = ins.sc_const
                cv = self.c[creg][ccomp]
                if cabs:
                    cv = abs(cv)
                treg, tcomp, _ = ins.sc_temp
                tv = st.r[treg][tcomp]
                if neg:
                    cv, tv = -cv, -tv
                sres = _scalar_op(sname, 0.0, 0.0, st, cv, tv)
            else:
                ops = ucode.SCALAR_OPS[ins.sop][1]
                if ops == 0:
                    a = b = 0.0
                else:
                    v = self._read(ins.srcs[2], st)
                    a, b = v[3], v[0]
                sres = _scalar_op(sname, a, b, st)
            if ins.sclamp:
                sres = _sat(sres)
            st.ps = sres
        # writes
        if ins.export:
            o = st.exports.setdefault(ins.vdst, [0.0, 0.0, 0.0, 0.0])
            vm = ins.vmask & ~ins.smask
            sm = ins.smask & ~ins.vmask
            one = ins.vmask & ins.smask
            for i in range(4):
                if vm >> i & 1 and vres is not None:
                    o[i] = vres[i]
                elif sm >> i & 1 and sres is not None:
                    o[i] = sres
                elif one >> i & 1:
                    o[i] = 1.0
                elif ins.sdst_rel and not ((ins.vmask | ins.smask) >> i & 1):
                    o[i] = 0.0
            return
        if vres is not None and ins.vmask:
            r = st.r[ins.vdst + (st.aL if ins.vdst_rel else 0)]
            for i in range(4):
                if ins.vmask >> i & 1:
                    r[i] = vres[i]
        if sres is not None and ins.smask:
            r = st.r[ins.sdst + (st.aL if ins.sdst_rel else 0)]
            for i in range(4):
                if ins.smask >> i & 1:
                    r[i] = sres

    def _fetch(self, f: Fetch, st: PixelState):
        if f.predicated and st.p0 != f.pred_cond:
            return
        if f.op != 1:
            raise SimError(f"fetch opcode {f.op} not implemented")
        if f.denorm or f.lod_bias or any(f.offsets):
            raise SimError("unnormalized coordinates, LOD bias and fetch offsets are not implemented")
        src = st.r[f.src + (st.aL if f.src_rel else 0)]
        u = src[f.src_comps[0]]
        v = src[f.src_comps[1]] if f.dim >= 1 else 0.0
        t = self.sampler(f.const, u, v)
        d = st.r[f.dst + (st.aL if f.dst_rel else 0)]
        for i, sel in enumerate(f.dst_sel):
            if sel < 4:
                d[i] = t[sel]
            elif sel == 4:
                d[i] = 0.0
            elif sel == 5:
                d[i] = 1.0
            elif sel == 7:
                pass
            else:
                raise SimError(f"fetch destination selector {sel}")

    def run(self, inputs: dict) -> PixelState:
        """inputs: {register: [x, y, z, w]} interpolated values (r0 = TEXCOORD0 here)."""
        st = PixelState()
        for k, v in inputs.items():
            st.r[k] = list(v)
        cf = self.prog.cf
        loops = []      # (count remaining, step, saved aL)
        calls = []
        pc = 0
        guard = 0
        while pc < len(cf):
            guard += 1
            if guard > 100000:
                raise SimError("control flow does not terminate")
            c = cf[pc]
            op = c.opcode
            if op in ucode.CF_EXEC:
                if op in (1, 2):
                    run = True
                elif op in (3, 4, 13, 14):
                    run = bool(self.b.get(c.bool_address, False)) == bool(c.condition)
                else:  # 5, 6: predicate, evaluated once when the exec starts
                    run = st.p0 == bool(c.condition)
                if run:
                    for j in range(c.count):
                        ins = self.prog.slots[c.address + j]
                        if isinstance(ins, Fetch):
                            self._fetch(ins, st)
                        else:
                            self._alu(ins, st)
                if op in ucode.CF_END:
                    break
                pc += 1
            elif op == 7:        # loop start
                if c.loop_id not in self.loops:
                    raise SimError(f"no value for loop constant i{c.loop_id}")
                count, start, step = self.loops[c.loop_id]
                if count == 0:
                    pc = c.address
                    continue
                loops.append([count, step, st.aL])
                st.aL = start
                pc += 1
            elif op == 8:        # loop end
                top = loops[-1]
                top[0] -= 1
                st.aL += top[1]
                if top[0] > 0:
                    pc = c.address
                else:
                    st.aL = top[2]
                    loops.pop()
                    pc += 1
            elif op in (9, 11):  # cond call / cond jump
                uncond = (c.lo >> 13) & 1
                pred = (c.lo >> 14) & 1
                if uncond:
                    take = True
                elif pred:
                    take = st.p0 == bool(c.condition)
                else:
                    take = bool(self.b.get(c.bool_address, False)) == bool(c.condition)
                if take:
                    if op == 9:
                        calls.append(pc + 1)
                    pc = c.address
                else:
                    pc += 1
            elif op == 10:
                if not calls:
                    break
                pc = calls.pop()
            else:                # nop, alloc, vfetch_end
                pc += 1
        return st


# ---------------------------------------------------------------------------------------------
# texture sampling for the reference (bilinear, clamp to edge, texel centres at (i + 0.5) / n)
# ---------------------------------------------------------------------------------------------

class Texture:
    """RGBA8 texture for the reference sampler. data: bytes R, G, B, A per texel, row-major."""

    def __init__(self, width: int, height: int, rgba: bytes):
        self.w, self.h = width, height
        self.px = [tuple(rgba[i + k] / 255.0 for k in range(4)) for i in range(0, width * height * 4, 4)]

    def texel(self, x, y):
        x = 0 if x < 0 else self.w - 1 if x >= self.w else x
        y = 0 if y < 0 else self.h - 1 if y >= self.h else y
        return self.px[y * self.w + x]

    def sample_bilinear(self, u, v):
        if not (math.isfinite(u) and math.isfinite(v)):
            return (NAN, NAN, NAN, NAN)
        x = u * self.w - 0.5
        y = v * self.h - 0.5
        x0 = math.floor(x)
        y0 = math.floor(y)
        fx = x - x0
        fy = y - y0
        a = self.texel(x0, y0)
        b = self.texel(x0 + 1, y0)
        c = self.texel(x0, y0 + 1)
        d = self.texel(x0 + 1, y0 + 1)
        return tuple((a[k] * (1 - fx) + b[k] * fx) * (1 - fy) + (c[k] * (1 - fx) + d[k] * fx) * fy
                     for k in range(4))

    def sample_point(self, u, v):
        if not (math.isfinite(u) and math.isfinite(v)):
            return (NAN, NAN, NAN, NAN)
        return self.texel(math.floor(u * self.w), math.floor(v * self.h))
