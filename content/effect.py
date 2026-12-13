"""Effect reader: XNA 4.0 Xbox 360 effect binaries.

EffectReader payload (little-endian, like every XNB primitive): u32 byte count, then the
effect bytes. On the Xbox 360 the effect bytes are a **big-endian** Direct3D 9 effect
("fx_2_0" container) whose shader objects are Xenos shader containers instead of D3D9 token
streams. Layout as parsed by this module (all fields u32 big-endian on the 360, little-endian
on the PC; the same parser reads both, `Effect.big_endian` tells which):

    0x00  u32 0xBCF00BCF        XNA effect signature (EFFECT_MAGIC)
    0x04  u32 header size       (0x10): offset of the D3D effect
    0x08  u32 x2                0
    0x10  u32 0xFEFF0901        D3D9 effect tag, fx_2_0 (FX_TAG)
    0x14  u32 parameters_offset offset of the "body" below, relative to BASE = 0x18
    0x18  ...                   typedefs, names and values, all referenced by offsets
                                relative to BASE (the "data area")
    BASE+parameters_offset:
          u32 parameter_count, u32 technique_count, u32 (unknown), u32 object_count
          parameter_count x parameter     (see _parse_parameter)
          technique_count x technique     (u32 name, u32 annotation_count, u32 pass_count,
                                           annotations, passes)
            pass:  u32 name, u32 annotation_count, u32 state_count, annotations, states
            state: u32 operation, u32 index, u32 typedef offset, u32 value offset
          u32 string_count, u32 resource_count
          string_count x   (u32 object id, u32 size, size bytes padded to 4)
          resource_count x (u32 technique_index, u32 index, u32 element_index, u32 state_index,
                            u32 usage, u32 size, size bytes padded to 4)

This is the layout Wine's d3dx9 effect parser reads (dlls/d3dx9_36/effect.c:
d3dx_parse_effect, d3dx_parse_effect_typedef, d3dx_parse_resource); the field names here
follow it. Resources with technique_index != 0xFFFFFFFF attach their data to
technique[technique_index].pass[index].state[state_index]; otherwise to
parameter[index] (element element_index), sampler state state_index.

The state *operation* numbers differ between the PC and the 360 effect compilers (the pixel
shader state is 0x93 on the PC and 0x5D on the 360 in this game), so shader states are found
by the parameter type of the state's typedef (D3DXPT_PIXELSHADER / D3DXPT_VERTEXSHADER).

A shader blob on the 360 is a Xenos shader container (see parse_shader_container); on the PC
it is a D3D9 token stream (0xFFFF0200 = ps_2_0, 0xFFFE0200 = vs_2_0, ...).
"""
from __future__ import annotations

import struct
from dataclasses import dataclass, field

from .xnb import type_reader

EFFECT_MAGIC = 0xBCF00BCF
FX_TAG = 0xFEFF0901

PARAM_TYPES = ["void", "bool", "int", "float", "string", "texture", "texture1d", "texture2d",
               "texture3d", "texturecube", "sampler", "sampler1d", "sampler2d", "sampler3d",
               "samplercube", "pixelshader", "vertexshader", "pixelfragment", "vertexfragment",
               "unsupported"]
PARAM_CLASSES = ["scalar", "vector", "matrix_rows", "matrix_columns", "object", "struct"]
PT_STRING, PT_SAMPLER, PT_SAMPLERCUBE, PT_PIXELSHADER, PT_VERTEXSHADER = 4, 10, 14, 15, 16
PC_OBJECT, PC_STRUCT = 4, 5


class EffectError(Exception):
    pass


@dataclass
class Typedef:
    type: int
    cls: int
    name: str
    semantic: str
    element_count: int
    rows: int = 0
    columns: int = 0
    members: list = field(default_factory=list)

    @property
    def type_name(self):
        return PARAM_TYPES[self.type] if self.type < len(PARAM_TYPES) else f"type{self.type}"

    def describe(self) -> str:
        t = self.type_name
        if self.cls in (1, 2, 3) or (self.cls == 0 and (self.rows, self.columns) != (1, 1)):
            t += f"{self.rows}x{self.columns}" if self.cls in (2, 3) else f"{self.columns}"
        if self.cls == PC_STRUCT:
            t = "struct{" + "; ".join(m.describe() + " " + m.name for m in self.members) + "}"
        if self.element_count:
            t += f"[{self.element_count}]"
        return t


@dataclass
class State:
    operation: int
    index: int
    typedef: Typedef
    value: object            # parsed value (object id for object types, raw bytes otherwise)
    data: bytes | None = None  # attached resource (shader blob, ...)
    usage: int | None = None


@dataclass
class Parameter:
    typedef: Typedef
    flags: int
    annotations: list
    value: object

    @property
    def name(self):
        return self.typedef.name


@dataclass
class Pass:
    name: str
    annotations: list
    states: list

    def shaders(self):
        """(kind, State) for every shader state: kind 'ps' or 'vs'."""
        out = []
        for s in self.states:
            if s.typedef.type == PT_PIXELSHADER:
                out.append(("ps", s))
            elif s.typedef.type == PT_VERTEXSHADER:
                out.append(("vs", s))
        return out


@dataclass
class Technique:
    name: str
    annotations: list
    passes: list


@dataclass
class Effect:
    big_endian: bool
    parameters: list
    techniques: list
    object_count: int
    strings: dict
    raw: bytes

    def shader_blobs(self):
        """Yield (technique, pass, kind, blob) for every shader attached to a pass."""
        for t in self.techniques:
            for p in t.passes:
                for kind, s in p.shaders():
                    if s.data is not None:
                        yield t, p, kind, s.data


class _R:
    def __init__(self, data, base, be):
        self.d = data
        self.base = base
        self.fmt = ">I" if be else "<I"

    def u32_at(self, off):
        if off < 0 or off + 4 > len(self.d):
            raise EffectError(f"read past end at 0x{off:x}")
        return struct.unpack_from(self.fmt, self.d, off)[0]

    def string_at(self, rel):
        """Length-prefixed string at BASE+rel (length includes the terminating NUL)."""
        if rel == 0:
            return ""
        off = self.base + rel
        n = self.u32_at(off)
        s = self.d[off + 4:off + 4 + n]
        return s.split(b"\0", 1)[0].decode("latin-1")


class _Cursor:
    def __init__(self, r: _R, pos: int):
        self.r = r
        self.pos = pos

    def u32(self):
        v = self.r.u32_at(self.pos)
        self.pos += 4
        return v


def _parse_typedef(r: _R, cur: _Cursor) -> Typedef:
    t = Typedef(cur.u32(), cur.u32(), "", "", 0)
    t.name = r.string_at(cur.u32())
    t.semantic = r.string_at(cur.u32())
    t.element_count = cur.u32()
    if t.cls in (0, 1, 2, 3):
        t.columns = cur.u32()
        t.rows = cur.u32()
    elif t.cls == PC_STRUCT:
        n = cur.u32()
        t.members = [_parse_typedef(r, cur) for _ in range(n)]
    return t


def _value_size(t: Typedef) -> int:
    n = max(1, t.element_count)
    if t.cls == PC_STRUCT:
        return n * sum(_value_size(m) for m in t.members)
    if t.cls == PC_OBJECT:
        return -1
    return n * t.rows * t.columns * 4


def _parse_value(r: _R, t: Typedef, rel: int):
    """Initial value of a parameter/annotation/state at BASE+rel."""
    off = r.base + rel
    if t.cls == PC_OBJECT:
        n = max(1, t.element_count)
        if PT_SAMPLER <= t.type <= PT_SAMPLERCUBE:
            cur = _Cursor(r, off)
            vals = []
            for _ in range(n):
                count = cur.u32()
                states = []
                for _ in range(count):
                    op, idx = cur.u32(), cur.u32()
                    td = _parse_typedef(r, _Cursor(r, r.base + cur.u32()))
                    vrel = cur.u32()
                    states.append(State(op, idx, td, _parse_value(r, td, vrel)))
                vals.append(states)
            return vals if t.element_count else vals[0]
        ids = [r.u32_at(off + 4 * i) for i in range(n)]
        return ids if t.element_count else ids[0]
    size = _value_size(t)
    raw = r.d[off:off + size]
    if t.cls != PC_STRUCT and t.type == 3:
        vals = list(struct.unpack((">" if r.fmt[0] == ">" else "<") + "%df" % (size // 4), raw))
        return vals
    if t.cls != PC_STRUCT and t.type in (1, 2):
        return list(struct.unpack((">" if r.fmt[0] == ">" else "<") + "%di" % (size // 4), raw))
    return raw


def _parse_annotations(r, cur, n):
    out = []
    for _ in range(n):
        td = _parse_typedef(r, _Cursor(r, r.base + cur.u32()))
        out.append((td, _parse_value(r, td, cur.u32())))
    return out


def parse_effect(data: bytes) -> Effect:
    if len(data) < 0x18:
        raise EffectError("effect too short")
    be = struct.unpack_from(">I", data, 0)[0] == EFFECT_MAGIC
    if not be and struct.unpack_from("<I", data, 0)[0] != EFFECT_MAGIC:
        raise EffectError("missing 0xBCF00BCF effect signature")
    fmt = ">I" if be else "<I"
    hdr = struct.unpack_from(fmt, data, 4)[0]
    if struct.unpack_from(fmt, data, hdr)[0] != FX_TAG:
        raise EffectError("missing fx_2_0 tag 0xFEFF0901")
    base = hdr + 8
    r = _R(data, base, be)
    cur = _Cursor(r, base + r.u32_at(hdr + 4))
    nparams, ntech, _unknown, nobjects = cur.u32(), cur.u32(), cur.u32(), cur.u32()
    params = []
    for _ in range(nparams):
        td = _parse_typedef(r, _Cursor(r, base + cur.u32()))
        vrel = cur.u32()
        flags = cur.u32()
        nann = cur.u32()
        ann = _parse_annotations(r, cur, nann)
        params.append(Parameter(td, flags, ann, _parse_value(r, td, vrel)))
    techs = []
    for _ in range(ntech):
        name = r.string_at(cur.u32())
        nann, npass = cur.u32(), cur.u32()
        ann = _parse_annotations(r, cur, nann)
        passes = []
        for _ in range(npass):
            pname = r.string_at(cur.u32())
            pann_n, nstates = cur.u32(), cur.u32()
            pann = _parse_annotations(r, cur, pann_n)
            states = []
            for _ in range(nstates):
                op, idx = cur.u32(), cur.u32()
                td = _parse_typedef(r, _Cursor(r, base + cur.u32()))
                states.append(State(op, idx, td, _parse_value(r, td, cur.u32())))
            passes.append(Pass(pname, pann, states))
        techs.append(Technique(name, ann, passes))
    nstrings, nres = cur.u32(), cur.u32()
    strings = {}
    for _ in range(nstrings):
        oid, size = cur.u32(), cur.u32()
        strings[oid] = data[cur.pos:cur.pos + size].split(b"\0", 1)[0].decode("latin-1")
        cur.pos += (size + 3) & ~3
    for _ in range(nres):
        ti, idx, ei, si, usage, size = (cur.u32() for _ in range(6))
        blob = data[cur.pos:cur.pos + size]
        if len(blob) != size:
            raise EffectError("resource runs past the end of the effect")
        cur.pos += (size + 3) & ~3
        if ti != 0xFFFFFFFF:
            st = techs[ti].passes[idx].states[si]
        else:
            v = params[idx].value
            if ei != 0xFFFFFFFF:
                v = v[ei]
            st = v[si]
        st.data, st.usage = blob, usage
    return Effect(be, params, techs, nobjects, strings, data)


# ---------------------------------------------------------------------------------------------
# Xenos shader container (the blob attached to a shader state on the 360)
# ---------------------------------------------------------------------------------------------
#
# Observed layout (big-endian u32s; field names are ours, meanings established on the 15
# effects of this game and cross-checked against the CTAB contents and the microcode):
#
#   0x00 magic           0x102A1100 | kind  (low byte: 0x00 here for pixel shaders, 0x01
#                        for vertex shaders)
#   0x04 virtual_size    bytes of the header + tables part ("virtual" data)
#   0x08 physical_size   bytes of microcode that follow the virtual part
#   0x0C (unknown)
#   0x10 ctab_offset     offset of: u32 ctab_size, then a D3DXSHADER_CONSTANTTABLE
#                        ("CTAB" without the fourcc): Size, Creator, Version, Constants,
#                        ConstantInfo, Flags, Target; offsets inside it are relative to it
#   0x14 defs_offset     0, or offset of the literal-constant definition table, which runs
#                        up to info_offset: u32 0, u32 float range count (1), u32 int range
#                        count (0/1), u32 0, u32 (table byte size?), then per float range
#                        u16 first register in the 512-entry constant file (PS: 256 + cN),
#                        u16 dword count, u32 0, u32 0; int ranges look like u32 0x239C0001,
#                        u32 value (7 in burst, where the loop reads i31 and the PC build
#                        unrolls 7 iterations) -- the int part is recorded, not interpreted
#   0x18 info_offset     offset of the program info block (u32s up to virtual_size):
#                        info[0] = byte offset of the microcode inside the physical part,
#                        info[1] = microcode byte size, info[2..] program control words
#                        (not interpreted)
#   0x1C, 0x20           (unknown, 0 here)
#   virtual_size ..      physical part, physical_size bytes:
#                          [0, info[0])              literal constant image, 16 bytes per
#                                                    float4 register, ending at c255
#                          [info[0], info[0]+info[1]) microcode (big-endian dwords)
#
# The literal mapping (image ends at c255; register = 256 - n + k) was verified on agua,
# burst, bloom, motionblur and thresh by matching the literal values against the `def`
# constants of the PC build's ps_2_0 code, and agrees with the definition table's float range
# on all 13 shaders that have one. The microcode is disassembled by content/ucode.py.

SHADER_MAGIC = 0x102A1100

REGISTER_SETS = ["bool", "int4", "float4", "sampler"]


@dataclass
class ShaderConstant:
    name: str
    register_set: int
    register_index: int
    register_count: int
    type_class: int
    type: int
    rows: int
    columns: int
    elements: int
    default: bytes | None = None

    def describe(self):
        rs = REGISTER_SETS[self.register_set] if self.register_set < 4 else str(self.register_set)
        pre = {"bool": "b", "int4": "i", "float4": "c", "sampler": "s"}.get(rs, "?")
        return f"{self.name}: {pre}{self.register_index}" + (f"..{pre}{self.register_index + self.register_count - 1}" if self.register_count > 1 else "")


@dataclass
class XenosShader:
    kind: str            # 'ps' or 'vs'
    magic: int
    virtual_size: int
    physical_size: int
    header: tuple
    ctab_version: int
    ctab_target: str
    ctab_creator: str
    constants: list
    info: tuple
    physical: bytes      # the whole physical part
    literal_data: bytes  # physical[:info[0]] (literal constant image, see docs/CONTENT.md)
    microcode: bytes     # physical[info[0]:info[0] + info[1]]
    definitions: tuple = ()  # u32s from header[5] up to header[6] (empty when header[5] == 0)

    @property
    def literal_base(self) -> int:
        """First float constant register covered by literal_data: the image ends at c255."""
        return 256 - len(self.literal_data) // 16

    def literal_registers(self) -> dict:
        """{register index: (x, y, z, w)} for the literal constant image."""
        n = len(self.literal_data) // 16
        vals = struct.unpack(">%df" % (4 * n), self.literal_data[:16 * n])
        return {self.literal_base + i: vals[4 * i:4 * i + 4] for i in range(n)}

    def float_literal_range(self):
        """(first register in the 512-entry shared constant file, dword count) from the
        definition table, or None. Pixel shader constants occupy entries 256..511."""
        d = self.definitions
        if len(d) >= 6 and d[1] >= 1:
            return d[5] >> 16, d[5] & 0xFFFF
        return None

    def dwords(self):
        return struct.unpack(">%dI" % (len(self.microcode) // 4), self.microcode)


def parse_ctab(blob: bytes, off: int, be: bool = True):
    """D3DXSHADER_CONSTANTTABLE at `off` (offsets inside relative to `off`)."""
    e = ">" if be else "<"
    size, creator, version, n, info, flags, target = struct.unpack_from(e + "7I", blob, off)

    def cstr(o):
        s = blob[off + o:]
        return s.split(b"\0", 1)[0].decode("latin-1")

    consts = []
    for i in range(n):
        name, rset, ridx, rcnt, _res, tinfo, dflt = struct.unpack_from(e + "IHHHHII", blob, off + info + 20 * i)
        tc, tt, rows, cols, elems, members, minfo = struct.unpack_from(e + "HHHHHHI", blob, off + tinfo)
        dv = blob[off + dflt:off + dflt + rcnt * 16] if dflt else None
        consts.append(ShaderConstant(cstr(name), rset, ridx, rcnt, tc, tt, rows, cols, elems, dv))
    return version, cstr(target), cstr(creator), consts


def parse_shader_container(blob: bytes) -> XenosShader:
    if len(blob) < 0x24:
        raise EffectError("shader container too short")
    hdr = struct.unpack_from(">9I", blob, 0)
    magic, vsize, psize = hdr[0], hdr[1], hdr[2]
    if magic & 0xFFFFFF00 != SHADER_MAGIC:
        raise EffectError(f"not a Xenos shader container (magic 0x{magic:08x})")
    if vsize + psize != len(blob):
        raise EffectError(f"container sizes {vsize}+{psize} != blob size {len(blob)}")
    ctab_off = hdr[4]
    version, target, creator, consts = 0, "", "", []
    if ctab_off:
        version, target, creator, consts = parse_ctab(blob, ctab_off + 4, True)
    info_off = hdr[6]
    info = struct.unpack_from(">%dI" % ((vsize - info_off) // 4), blob, info_off) if info_off else ()
    kind = "vs" if (magic & 0xFF) == 1 else "ps"
    if version >> 16 == 0xFFFE:
        kind = "vs"
    elif version >> 16 == 0xFFFF:
        kind = "ps"
    phys = blob[vsize:vsize + psize]
    code_off, code_len = (info[0], info[1]) if len(info) >= 2 else (0, psize)
    if code_off + code_len > psize:
        raise EffectError("microcode range outside the physical data")
    defs = ()
    if hdr[5] and info_off > hdr[5]:
        defs = struct.unpack_from(">%dI" % ((info_off - hdr[5]) // 4), blob, hdr[5])
    return XenosShader(kind, magic, vsize, psize, hdr, version, target, creator, consts, info,
                       phys, phys[:code_off], phys[code_off:code_off + code_len], defs)


@type_reader("EffectReader")
def read_effect(ctx, info):
    n = ctx.r.u32()
    code = ctx.r.bytes(n)
    try:
        return parse_effect(code)
    except EffectError:
        return {"bytecode": code}
