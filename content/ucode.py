"""Disassembler for Xenos (Xbox 360 GPU) shader microcode.

Reference: the instruction word layouts below follow Xenia's src/xenia/gpu/ucode.h
(Copyright Ben Vanik / Xenia project, BSD 3-clause licence), cross-checked against Mesa's
freedreno a2xx headers (instr-a2xx.h, MIT licence; the Adreno 2xx is a descendant of the
Xenos ALU design). No code is copied from either project; this is an independent Python
implementation of the documented bit layouts, and opcode names follow Xenia's spelling.
Everything here was checked on the 15 pixel shaders of this game (docs/CONTENT.md).

Microcode is a sequence of big-endian u32s. It is made of 96-bit (3 dword) slots. The
program starts with control-flow (CF) slots; each CF slot holds two 48-bit CF instructions:

    slot dwords d0, d1, d2:
      cf A = d0 | (d1 & 0xFFFF) << 32
      cf B = (d1 >> 16) | d2 << 16
    48-bit CF instruction: opcode = bits 44..47; address mode = bit 43.

Exec-type CF instructions (exec, exec_end, cond_exec*, cond_exec_pred*) name a run of
`count` ALU/fetch slots starting at slot `address` (slot numbers count from the start of the
microcode, CF slots included). The CF program ends at the first exec_end-type instruction
(any further CF slots are not reached; they are listed until the first instruction slot).
"""
from __future__ import annotations

import struct
from dataclasses import dataclass

# ---------------------------------------------------------------------------------------------
# Control flow
# ---------------------------------------------------------------------------------------------

CF_OPCODES = {
    0: "nop", 1: "exec", 2: "exece", 3: "cexec", 4: "cexece", 5: "cexec_pred",
    6: "cexece_pred", 7: "loop", 8: "endloop", 9: "ccall", 10: "ret", 11: "cjmp",
    12: "alloc", 13: "cexec_pred_clean", 14: "cexece_pred_clean", 15: "vfetch_end",
}
CF_EXEC = {1, 2, 3, 4, 5, 6, 13, 14}
CF_END = {2, 4, 6, 14}
ALLOC_TYPES = {0: "none", 1: "position", 2: "interpolators", 3: "memory"}
# alloc type 2 is "interpolators" in a vertex shader and "colors" in a pixel shader


def split_cf_slot(d0: int, d1: int, d2: int):
    """Two 48-bit CF instructions from one 96-bit slot (as (lo32, hi16) pairs)."""
    a = (d0, d1 & 0xFFFF)
    b = (((d1 >> 16) | (d2 << 16)) & 0xFFFFFFFF, d2 >> 16)
    return a, b


@dataclass
class CfInstr:
    opcode: int
    lo: int      # bits 0..31
    hi: int      # bits 32..47

    @property
    def name(self):
        return CF_OPCODES[self.opcode]

    # --- exec family (ControlFlowExecInstruction / CondExec / CondExecPred) ---
    # lo: address 0..11, count 12..14, is_yield 15, sequence 16..27, vc_hi 28..31
    # hi: vc_lo 0..1 (bits 32..33)
    #     exec:          is_predicate_clean = bit 9 (bit 41)
    #     cond_exec and cond_exec_pred_clean (opcodes 3, 4, 13, 14): bool_address = bits
    #                    2..9 (34..41), condition = bit 10 (42). Despite Xenia's name, 13/14
    #                    test a *boolean constant* like 3/4 (and also clean the predicate):
    #                    in floor/thresh the bool parameter `green` (CTAB b0) selects between
    #                    two such blocks exactly as the PC build's `cmp` on `green` does.
    #     cond_exec_pred (5, 6): condition = bit 10 (42), tested against the predicate p0
    #     all:           address_mode = bit 11 (43), opcode = bits 12..15 (44..47)
    @property
    def address(self):
        if self.opcode in (7, 8, 9, 11):
            return self.lo & 0x1FFF
        return self.lo & 0xFFF

    @property
    def count(self):
        return (self.lo >> 12) & 7

    @property
    def is_yield(self):
        return (self.lo >> 15) & 1

    @property
    def sequence(self):
        return (self.lo >> 16) & 0xFFF

    @property
    def bool_address(self):
        return (self.hi >> 2) & 0xFF

    @property
    def condition(self):
        return (self.hi >> 10) & 1

    @property
    def address_mode(self):
        return (self.hi >> 11) & 1

    @property
    def is_predicate_clean(self):
        return (self.hi >> 9) & 1

    # --- loop_start / loop_end: address 0..12, loop_id 16..20; loop_start repeat = bit 13;
    #     loop_end is_predicated_break = bit 21, condition = bit 42
    @property
    def loop_id(self):
        return (self.lo >> 16) & 0x1F

    # --- alloc: size 0..2 (lo), is_unserialized = bit 40, alloc_type = bits 41..42
    @property
    def alloc_size(self):
        return self.lo & 7

    @property
    def alloc_type(self):
        return (self.hi >> 9) & 3

    def text(self, shader_kind="ps") -> str:
        op = self.opcode
        n = self.name
        if op in CF_EXEC:
            s = f"{n} addr={self.address} cnt={self.count}"
            if op in (3, 4, 13, 14):
                s = f"{n} {'' if self.condition else '!'}b{self.bool_address} addr={self.address} cnt={self.count}"
            elif op in (5, 6):
                s = f"{n} {'' if self.condition else '!'}p0 addr={self.address} cnt={self.count}"
            if self.is_yield:
                s += " yield"
            return s
        # loop/call/jump targets are CF instruction indices (cfN)
        if op == 7:
            return f"loop i{self.loop_id}, exit=cf{self.address}" + (" repeat" if (self.lo >> 13) & 1 else "")
        if op == 8:
            return f"endloop i{self.loop_id}, body=cf{self.address}"
        if op in (9, 11):
            uncond = (self.lo >> 13) & 1
            pred = (self.lo >> 14) & 1
            cond = "" if uncond else (f"{'' if self.condition else '!'}p0 " if pred else f"{'' if self.condition else '!'}b{self.bool_address} ")
            return f"{n} {cond}cf{self.address}"
        if op == 12:
            t = ALLOC_TYPES[self.alloc_type]
            if t == "interpolators" and shader_kind == "ps":
                t = "colors"
            return f"alloc {t} size={self.alloc_size}"
        return n


def parse_cf(lo: int, hi: int) -> CfInstr:
    return CfInstr((hi >> 12) & 0xF, lo, hi)


# ---------------------------------------------------------------------------------------------
# ALU
# ---------------------------------------------------------------------------------------------
#
# 96-bit ALU instruction, dwords w0 w1 w2 (Xenia AluInstruction):
#   w0:  vector_dest 0..5, vector_dest_rel 6, abs_constants 7, scalar_dest 8..13,
#        scalar_dest_rel 14, export_data 15, vector_write_mask 16..19,
#        scalar_write_mask 20..23, vector_clamp 24, scalar_clamp 25, scalar_opc 26..31
#   w1:  src3_swiz 0..7, src2_swiz 8..15, src1_swiz 16..23, src3_reg_negate 24,
#        src2_reg_negate 25, src1_reg_negate 26, pred_condition 27, is_predicated 28,
#        address_absolute 29, const_1_rel_abs 30, const_0_rel_abs 31
#   w2:  src3_reg 0..7, src2_reg 8..15, src1_reg 16..23, vector_opc 24..28,
#        src3_sel 29, src2_sel 30, src1_sel 31
#
# srcN_sel = 1: temporary register r(reg & 0x3F), reg bit 7 = absolute value, bit 6 =
# relative (aL) addressing; srcN_sel = 0: float constant c(reg), absolute value from
# abs_constants. Swizzles are 8 bits, 2 bits per component, *relative*: component i reads
# ((swiz >> 2i) + i) & 3, so 0x00 is .xyzw.
# The vector op reads src1[, src2[, src3]]; the scalar op reads src3 (see
# scalar_swizzle_uniform for what is and is not established about its components).
# On an export (export_data = 1) both ops write the export register vector_dest; a component
# set in both write masks receives the constant 1.0 (Xenia: GetConstant1WriteMask) -- the
# PC build's shaders confirm this where it occurs (alpha = 1.0 in agua/burst/...).

VECTOR_OPS = [  # (name, operand count)
    ("add", 2), ("mul", 2), ("max", 2), ("min", 2), ("seq", 2), ("sgt", 2), ("sge", 2),
    ("sne", 2), ("frc", 1), ("trunc", 1), ("floor", 1), ("mad", 3), ("cndeq", 3),
    ("cndge", 3), ("cndgt", 3), ("dp4", 2), ("dp3", 2), ("dp2add", 3), ("cube", 2),
    ("max4", 1), ("setp_eq_push", 2), ("setp_ne_push", 2), ("setp_gt_push", 2),
    ("setp_ge_push", 2), ("kill_eq", 2), ("kill_gt", 2), ("kill_ge", 2), ("kill_ne", 2),
    ("dst", 2), ("maxa", 2),
]
SCALAR_OPS = [  # (name, operand components: 0 = none, 1 = one, 2 = two, 'c' = const*temp)
    ("adds", 2), ("adds_prev", 1), ("muls", 2), ("muls_prev", 1), ("muls_prev2", 2),
    ("maxs", 2), ("mins", 2), ("seqs", 1), ("sgts", 1), ("sges", 1), ("snes", 1),
    ("frcs", 1), ("truncs", 1), ("floors", 1), ("exp", 1), ("logc", 1), ("log", 1),
    ("rcpc", 1), ("rcpf", 1), ("rcp", 1), ("rsqc", 1), ("rsqf", 1), ("rsq", 1),
    ("maxas", 2), ("maxasf", 2), ("subs", 2), ("subs_prev", 1), ("setp_eq", 1),
    ("setp_ne", 1), ("setp_gt", 1), ("setp_ge", 1), ("setp_inv", 1), ("setp_pop", 1),
    ("setp_clr", 0), ("setp_rstr", 1), ("kills_eq", 1), ("kills_gt", 1), ("kills_ge", 1),
    ("kills_ne", 1), ("kills_one", 1), ("sqrt", 1), ("op41", 1), ("mulsc0", "c"),
    ("mulsc1", "c"), ("addsc0", "c"), ("addsc1", "c"), ("subsc0", "c"), ("subsc1", "c"),
    ("sin", 1), ("cos", 1), ("retain_prev", 0),
]
SCALAR_RETAIN_PREV = 50
XYZW = "xyzw"


def alu_swizzle(swiz: int):
    """Relative 8-bit ALU source swizzle -> 4 component indices."""
    return [((swiz >> (2 * i)) + i) & 3 for i in range(4)]


def swizzle_text(comps) -> str:
    s = "".join(XYZW[c] for c in comps)
    if s == "xyzw":
        return ""
    if len(set(s)) == 1:
        return "." + s[0]
    return "." + s


def mask_text(mask: int) -> str:
    return "".join(XYZW[i] if mask >> i & 1 else "_" for i in range(4))


@dataclass
class AluInstr:
    w0: int
    w1: int
    w2: int

    def f0(self, lo, n):
        return (self.w0 >> lo) & ((1 << n) - 1)

    def f1(self, lo, n):
        return (self.w1 >> lo) & ((1 << n) - 1)

    def f2(self, lo, n):
        return (self.w2 >> lo) & ((1 << n) - 1)

    vector_dest = property(lambda s: s.f0(0, 6))
    vector_dest_rel = property(lambda s: s.f0(6, 1))
    abs_constants = property(lambda s: s.f0(7, 1))
    scalar_dest = property(lambda s: s.f0(8, 6))
    scalar_dest_rel = property(lambda s: s.f0(14, 1))
    export_data = property(lambda s: s.f0(15, 1))
    vector_write_mask = property(lambda s: s.f0(16, 4))
    scalar_write_mask = property(lambda s: s.f0(20, 4))
    vector_clamp = property(lambda s: s.f0(24, 1))
    scalar_clamp = property(lambda s: s.f0(25, 1))
    scalar_opc = property(lambda s: s.f0(26, 6))
    pred_condition = property(lambda s: s.f1(27, 1))
    is_predicated = property(lambda s: s.f1(28, 1))
    address_absolute = property(lambda s: s.f1(29, 1))
    const_1_rel_abs = property(lambda s: s.f1(30, 1))
    const_0_rel_abs = property(lambda s: s.f1(31, 1))
    vector_opc = property(lambda s: s.f2(24, 5))

    def src_swiz(self, i):      # i = 1, 2, 3
        return self.f1(8 * (3 - i), 8)

    def src_negate(self, i):
        return self.f1(24 + (3 - i), 1)

    def src_reg(self, i):
        return self.f2(8 * (3 - i), 8)

    def src_sel(self, i):       # 1 = temporary register, 0 = constant
        return self.f2(29 + (3 - i), 1)


# export register names
PS_EXPORTS = {0: "oC0", 1: "oC1", 2: "oC2", 3: "oC3", 61: "oDepth"}
VS_EXPORTS = {62: "oPos", 63: "oPts"}


def _export_name(reg, kind):
    if kind == "ps":
        return PS_EXPORTS.get(reg, f"export{reg}")
    return VS_EXPORTS.get(reg, f"o{reg}" if reg < 16 else f"export{reg}")


class _ConstRel:
    """Tracks which of the (at most two) constant operands of an instruction this is, for the
    const_0_rel_abs / const_1_rel_abs bits."""


def _src_text(ins: AluInstr, i: int, comps, const_slot: int) -> str:
    reg = ins.src_reg(i)
    neg = "-" if ins.src_negate(i) else ""
    sw = swizzle_text(comps)
    if ins.src_sel(i):
        idx = reg & 0x3F
        r = f"r[{idx}+aL]" if reg & 0x40 else f"r{idx}"
        if reg & 0x80:
            return f"{neg}|{r}{sw}|"
        return f"{neg}{r}{sw}"
    rel = ins.const_0_rel_abs if const_slot == 0 else ins.const_1_rel_abs
    # relative constant addressing: address_absolute = 1 -> relative to a0, 0 -> to the loop
    # index aL (Xenia's naming of the bit is misleading; main.old indexes its light arrays
    # with aL inside loops and never sets a0)
    if rel and ins.address_absolute:
        r = f"c[{reg}+a0]"
    elif rel:
        r = f"c[{reg}+aL]"
    else:
        r = f"c{reg}"
    if ins.abs_constants:
        return f"{neg}|{r}{sw}|"
    return f"{neg}{r}{sw}"


def scalar_swizzle_uniform(ins: AluInstr) -> bool:
    """True if the scalar operand's swizzle reads one component in all four lanes."""
    return len(set(alu_swizzle(ins.src_swiz(3)))) == 1


def disasm_alu(ins: AluInstr, kind: str = "ps", consts_used=None):
    """Return a list of text lines (vector op, scalar op) for one ALU instruction."""
    out = []
    pred = ""
    if ins.is_predicated:
        pred = f"({'' if ins.pred_condition else '!'}p0) "
    export = ins.export_data
    vmask = ins.vector_write_mask
    smask = ins.scalar_write_mask
    one_mask = 0
    if export:
        one_mask = vmask & smask            # both set on an export: constant 1.0
        vmask &= ~one_mask
        smask &= ~one_mask
    # constant operand slots: the first constant operand read uses const_0_rel_abs, the second
    # const_1_rel_abs, in src1, src2, src3 order
    slot = 0
    slots = {}
    for i in (1, 2, 3):
        if not ins.src_sel(i):
            slots[i] = slot
            slot += 1
    vop, vn = VECTOR_OPS[ins.vector_opc] if ins.vector_opc < len(VECTOR_OPS) else (f"vop{ins.vector_opc}", 2)
    if vmask or one_mask or not (smask or export) or vop.startswith(("kill", "setp", "maxa")):
        dest = _export_name(ins.vector_dest, kind) if export else (
            f"r[{ins.vector_dest}+aL]" if ins.vector_dest_rel else f"r{ins.vector_dest}")
        srcs = []
        for i in range(1, vn + 1):
            srcs.append(_src_text(ins, i, alu_swizzle(ins.src_swiz(i)), slots.get(i, 0)))
            if consts_used is not None and not ins.src_sel(i):
                consts_used.add(ins.src_reg(i))
        sat = "_sat" if ins.vector_clamp else ""
        line = f"{pred}{vop}{sat} {dest}.{mask_text(vmask)}, " + ", ".join(srcs)
        if one_mask:
            line += f"    ; {dest}.{mask_text(one_mask)} = 1.0"
        out.append(line)
    sop = ins.scalar_opc
    if sop != SCALAR_RETAIN_PREV or smask:
        name, n = SCALAR_OPS[sop] if sop < len(SCALAR_OPS) else (f"sop{sop}", 1)
        if export:
            dest = _export_name(ins.vector_dest, kind)
        else:
            dest = f"r[{ins.scalar_dest}+aL]" if ins.scalar_dest_rel else f"r{ins.scalar_dest}"
        comps = alu_swizzle(ins.src_swiz(3))
        sat = "_sat" if ins.scalar_clamp else ""
        if n == "c":
            # constant * temp forms: constant from src3 (component from swizzle bits 6..7 + 3),
            # temp register index from (opcode & 1) | (src3_swiz & 0x3C) | (src3_sel << 1),
            # temp component from swizzle bits 0..1
            sw = ins.src_swiz(3)
            treg = (sop & 1) | (sw & 0x3C) | (ins.src_sel(3) << 1)
            ccomp = ((sw >> 6) + 3) & 3
            tcomp = sw & 3
            cneg = "-" if ins.src_negate(3) else ""
            a = f"{cneg}c{ins.src_reg(3)}.{XYZW[ccomp]}"
            if consts_used is not None:
                consts_used.add(ins.src_reg(3))
            b = f"{cneg}r{treg}.{XYZW[tcomp]}"  # the src3 negate applies to both parts
            line = f"{pred}{name}{sat} {dest}.{mask_text(smask)}, {a}, {b}"
        elif n == 0:
            line = f"{pred}{name}{sat} {dest}.{mask_text(smask)}"
        else:
            # Which swizzled components a scalar op reads is not settled by this game's code:
            # every scalar operand here has all four swizzle components equal (checked by
            # tests/content/test_effect.py), so the single component is printed; a mixed
            # swizzle is printed in full.
            src = _src_text(ins, 3, comps, slots.get(3, 0))
            if consts_used is not None and not ins.src_sel(3):
                consts_used.add(ins.src_reg(3))
            line = f"{pred}{name}{sat} {dest}.{mask_text(smask)}, {src}"
        out.append("+ " + line if out else line)
    return out


# ---------------------------------------------------------------------------------------------
# Fetch
# ---------------------------------------------------------------------------------------------
#
# 96-bit fetch instruction, opcode = w0 bits 0..4 (0 = vfetch, 1 = tfetch, 16..25 = the
# texture "get/set" ops).
#
# Texture fetch (Xenia TextureFetchInstruction):
#   w0:  opcode 0..4, src_reg 5..10, src_reg_am 11, dst_reg 12..17, dst_reg_am 18,
#        fetch_valid_only 19, const_index 20..24, tx_coord_denorm 25, src_swiz 26..31
#        (3 x 2 bits, absolute component indices)
#   w1:  dst_swiz 0..11 (4 x 3 bits: 0-3 = xyzw, 4 = 0.0, 5 = 1.0, 7 = keep), mag_filter 12..13,
#        min_filter 14..15, mip_filter 16..17, aniso_filter 18..20, arbitrary_filter 21..23,
#        vol_mag_filter 24..25, vol_min_filter 26..27, use_comp_lod 28, use_reg_lod 29,
#        unused 30, pred_select 31
#   w2:  use_reg_gradients 0, sample_location 1, lod_bias 2..8 (signed, /16), unused 9..13,
#        dimension 14..15 (0 1D, 1 2D, 2 3D, 3 cube), offset_x 16..20, offset_y 21..25,
#        offset_z 26..30 (signed, /2), pred_condition 31
#
# Vertex fetch (Xenia VertexFetchInstruction):
#   w0:  opcode 0..4, src_reg 5..10, src_reg_am 11, dst_reg 12..17, dst_reg_am 18,
#        must_be_one 19, const_index 20..24, const_index_sel 25..26, unused 27..29,
#        src_swiz 30..31
#   w1:  dst_swiz 0..11, format_comp_all 12, num_format_all 13, signed_rf_mode_all 14,
#        is_mini_fetch 15, data_format 16..21, unused 22, exp_adjust 23..28, unused 29..30,
#        pred_select 31
#   w2:  stride 0..7, offset 8..30, pred_condition 31

FETCH_OPCODES = {0: "vfetch", 1: "tfetch", 16: "getBCF", 17: "getCompTexLOD",
                 18: "getGradients", 19: "getWeights", 24: "setTexLOD", 25: "setGradientH",
                 26: "setGradientV"}
TEX_DIMS = {0: "1D", 1: "2D", 2: "3D", 3: "Cube"}
FILTERS = {0: "point", 1: "linear", 2: "basemap", 3: "fetchconst"}
DST_SWZ = "xyzw01?_"


def _signed(v, bits):
    return v - (1 << bits) if v >> (bits - 1) & 1 else v


@dataclass
class FetchInstr:
    w0: int
    w1: int
    w2: int

    @property
    def opcode(self):
        return self.w0 & 0x1F


def disasm_fetch(ins: FetchInstr) -> str:
    w0, w1, w2 = ins.w0, ins.w1, ins.w2
    op = w0 & 0x1F
    src = (w0 >> 5) & 0x3F
    dst = (w0 >> 12) & 0x3F
    src_am = "+aL" if (w0 >> 11) & 1 else ""
    dst_am = "+aL" if (w0 >> 18) & 1 else ""
    const = (w0 >> 20) & 0x1F
    dsw = "".join(DST_SWZ[(w1 >> (3 * i)) & 7] for i in range(4))
    pred = ""
    if (w1 >> 31) & 1:
        pred = f"({'' if (w2 >> 31) & 1 else '!'}p0) "
    if op == 1:
        ssw = "".join(XYZW[(w0 >> (26 + 2 * i)) & 3] for i in range(3))
        dim = (w2 >> 14) & 3
        n = {0: 1, 1: 2, 2: 3, 3: 3}[dim]
        attrs = []
        if (w0 >> 25) & 1:
            attrs.append("UnnormalizedTextureCoords=true")
        if (w0 >> 19) & 1 == 0:
            attrs.append("FetchValidOnly=false")
        for name, v in (("MagFilter", (w1 >> 12) & 3), ("MinFilter", (w1 >> 14) & 3),
                        ("MipFilter", (w1 >> 16) & 3)):
            if v != 3:
                attrs.append(f"{name}={FILTERS[v]}")
        if (w1 >> 18) & 7 != 7:
            attrs.append(f"AnisoFilter={(w1 >> 18) & 7}")
        if (w1 >> 29) & 1:
            attrs.append("UseRegisterLOD=true")
        if (w1 >> 28) & 1:
            attrs.append("UseComputedLOD=true")
        if w2 & 1:
            attrs.append("UseRegisterGradients=true")
        bias = _signed((w2 >> 2) & 0x7F, 7)
        if bias:
            attrs.append(f"LODBias={bias / 16:g}")
        for name, sh in (("OffsetX", 16), ("OffsetY", 21), ("OffsetZ", 26)):
            v = _signed((w2 >> sh) & 0x1F, 5)
            if v:
                attrs.append(f"{name}={v / 2:g}")
        s = f"{pred}tfetch{TEX_DIMS[dim]} r{dst}{dst_am}.{dsw}, r{src}{src_am}.{ssw[:n]}, tf{const}"
        return s + (", " + ", ".join(attrs) if attrs else "")
    if op == 0:
        ssw = XYZW[(w0 >> 30) & 3]
        cidx = const * 3 + ((w0 >> 25) & 3)
        fmt = (w1 >> 16) & 0x3F
        stride = w2 & 0xFF
        off = (w2 >> 8) & 0x7FFFFF
        mini = (w1 >> 15) & 1
        s = f"{pred}vfetch{'_mini' if mini else ''} r{dst}{dst_am}.{dsw}, r{src}{src_am}.{ssw}, vf{cidx}"
        attrs = [f"DataFormat={fmt}", f"Stride={stride}", f"Offset={off}",
                 "Signed=" + ("true" if (w1 >> 14) & 1 else "false"),
                 "NumFormat=" + ("integer" if (w1 >> 13) & 1 else "fraction")]
        return s + ", " + ", ".join(attrs)
    name = FETCH_OPCODES.get(op, f"fetch_op{op}")
    return f"{pred}{name} r{dst}{dst_am}.{dsw}, r{src}{src_am}, tf{const}"


# ---------------------------------------------------------------------------------------------
# Whole program
# ---------------------------------------------------------------------------------------------

@dataclass
class Disassembly:
    cf: list            # CfInstr in program order (up to and including the ending exec)
    lines: list         # text lines
    consts_used: set    # float constant indices read by ALU instructions
    fetch_consts: set   # texture fetch constant indices
    alu_count: int
    fetch_count: int
    unknown: list       # messages for anything not understood


def disassemble(dwords, kind: str = "ps") -> Disassembly:
    """Disassemble microcode given as a sequence of u32 (big-endian already decoded)."""
    n_slots = len(dwords) // 3
    slot = lambda i: dwords[3 * i:3 * i + 3]  # noqa: E731
    cf = []
    lines = []
    unknown = []
    consts_used = set()
    fetch_consts = set()
    alu_count = fetch_count = 0
    # CF slots run until the first slot referenced by an exec (instructions start there)
    first_instr = n_slots
    i = 0
    ended = False
    while i < n_slots and i < first_instr:
        for lo, hi in split_cf_slot(*slot(i)):
            c = parse_cf(lo, hi)
            if not ended:
                cf.append(c)
            if c.opcode in CF_EXEC and c.count and not ended:
                first_instr = min(first_instr, c.address)
            if c.opcode in CF_END:
                ended = True
        i += 1
    for k, c in enumerate(cf):
        lines.append(f"  cf{k:<3d} {c.text(kind)}")
        if c.opcode not in CF_EXEC:
            continue
        for j in range(c.count):
            a = c.address + j
            if a >= n_slots:
                unknown.append(f"cf{k}: instruction slot {a} past the end")
                break
            w = slot(a)
            seq = (c.sequence >> (2 * j)) & 3
            ser = " (serialize)" if seq & 2 else ""
            if seq & 1:
                fi = FetchInstr(*w)
                if fi.opcode == 1:
                    fetch_consts.add((w[0] >> 20) & 0x1F)
                fetch_count += 1
                lines.append(f"     {a:3d}  {disasm_fetch(fi)}{ser}")
            else:
                ai = AluInstr(*w)
                if ai.vector_opc >= len(VECTOR_OPS) or ai.scalar_opc >= len(SCALAR_OPS):
                    unknown.append(f"slot {a}: unknown ALU opcode v{ai.vector_opc} s{ai.scalar_opc}")
                alu_count += 1
                sop = ai.scalar_opc
                if (sop < len(SCALAR_OPS) and SCALAR_OPS[sop][1] in (1, 2)
                        and not scalar_swizzle_uniform(ai)):
                    unknown.append(f"slot {a}: scalar operand with a mixed swizzle (component use unverified)")
                txt = disasm_alu(ai, kind, consts_used)
                lines.append(f"     {a:3d}  {txt[0]}{ser}")
                for t in txt[1:]:
                    lines.append(f"          {t}")
    return Disassembly(cf, lines, consts_used, fetch_consts, alu_count, fetch_count, unknown)


def disassemble_bytes(code: bytes, kind: str = "ps") -> Disassembly:
    return disassemble(struct.unpack(">%dI" % (len(code) // 4), code), kind)
