"""Interpreter for Direct3D 9 pixel shaders (ps_2_0 + effect preshaders), from their text
disassembly. Used only as an independent cross-check of the Xenos semantics: the PC build's
effects are compiled from the same HLSL as the Xbox 360 ones, so for the same parameters and
textures both must produce the same pixels (tests/content/test_shader_translation.py).

`disassemble(blob)` calls D3DDisassemble from d3dcompiler_47.dll (Windows only); `PsProgram`
parses that text: the preshader (if any), its register table, the main shader's register
table, `def` constants and instructions. Implemented instructions: mov add sub mul mad min max
cmp lrp dp2add dp3 dp4 rcp rsq exp log pow frc abs sincos texld texkill (and the preshader's
neg/add/mul/rcp/mov/min/max). Source modifiers: negate. Swizzles shorter than four components
repeat their last component.
"""
from __future__ import annotations

import math
import re

NAN = float("nan")


def disassemble(blob: bytes) -> str:
    """Text disassembly of a D3D9 shader token stream (Windows, d3dcompiler_47.dll)."""
    import ctypes
    d3dc = ctypes.WinDLL("d3dcompiler_47.dll")
    out = ctypes.c_void_p()
    hr = d3dc.D3DDisassemble(ctypes.c_char_p(blob), ctypes.c_size_t(len(blob)), 0, None, ctypes.byref(out))
    if hr != 0:
        raise RuntimeError("D3DDisassemble failed 0x%08x" % (hr & 0xFFFFFFFF))
    vt = ctypes.cast(ctypes.cast(out, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
    get_ptr = ctypes.WINFUNCTYPE(ctypes.c_void_p, ctypes.c_void_p)(vt[3])
    get_size = ctypes.WINFUNCTYPE(ctypes.c_size_t, ctypes.c_void_p)(vt[4])
    release = ctypes.WINFUNCTYPE(ctypes.c_ulong, ctypes.c_void_p)(vt[2])
    text = ctypes.string_at(get_ptr(out), get_size(out)).decode("latin-1").rstrip("\0")
    release(out)
    return text


_OPND = re.compile(r"^(-?)([a-zA-Z]+)(\d*)(?:\.([xyzw]+))?$")
_REGLINE = re.compile(r"^//\s+(\w+)\s+([a-z])(\d+)\s+(\d+)\s*$")


def _split_args(s):
    """Split an operand list on commas outside parentheses."""
    out, depth, cur = [], 0, ""
    for ch in s:
        if ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
        if ch == "," and depth == 0:
            out.append(cur.strip())
            cur = ""
        else:
            cur += ch
    if cur.strip():
        out.append(cur.strip())
    return out


def _swz(s, n=4):
    if not s:
        return [0, 1, 2, 3]
    idx = ["xyzw".index(ch) for ch in s]
    while len(idx) < 4:
        idx.append(idx[-1])
    return idx


def _mask(s):
    if not s:
        return [0, 1, 2, 3]
    return ["xyzw".index(ch) for ch in s]


class PsProgram:
    def __init__(self, text: str):
        self.pre = []           # preshader instructions
        self.main = []          # main instructions
        self.defs = {}          # main constant register -> 4 floats
        self.pre_regs = {}      # name -> (set letter, index, size) for the preshader inputs
        self.regs = {}          # name -> (set letter, index, size) for the main shader
        self.version = None
        section = "head"
        table = {}
        for raw in text.splitlines():
            line = raw.strip()
            if not line:
                continue
            if line.startswith("//"):
                m = _REGLINE.match(line)
                if m and m.group(1) not in ("Name",):
                    table[m.group(1)] = (m.group(2), int(m.group(3)), int(m.group(4)))
                continue
            if line == "preshader":
                self.pre_regs = table
                table = {}
                section = "pre"
                continue
            if line.startswith("ps_") or line.startswith("vs_"):
                self.version = line
                self.regs = table
                table = {}
                section = "main"
                continue
            parts = line.split(None, 1)
            op = parts[0]
            args = _split_args(parts[1]) if len(parts) > 1 else []
            if section == "pre":
                self.pre.append((op, args))
            elif section == "main":
                if op == "def":
                    self.defs[int(args[0][1:])] = [float(x) for x in args[1:5]]
                elif op.startswith("dcl"):
                    continue
                else:
                    self.main.append((op, args))

    # ---------------------------------------------------------------------------------------
    def run(self, consts: dict, pre_inputs: dict, inputs: dict, sampler):
        """consts: {main c register: 4 floats} set by the application (by register);
        pre_inputs: {preshader c register: 4 floats}; inputs: {'t0': [...], 'v0': [...]};
        sampler(s_index, u, v) -> RGBA. Returns oC0."""
        c = {k: list(v) for k, v in consts.items()}
        # preshader: temporaries r#, reads its own c# inputs, writes main c# outputs
        if self.pre:
            pr = {}
            pc = {k: list(v) for k, v in pre_inputs.items()}
            for op, args in self.pre:
                dst = args[0]
                vals = [self._opnd(a, pr, pc, None, pre=True) for a in args[1:]]
                res = self._compute(op, vals, None)
                self._write(dst, res, pr, c, pre=True)
        for k, v in self.defs.items():
            c[k] = list(v)
        regs = {"r": {}, "t": {}, "v": {}, "o": {}}
        for k, v in inputs.items():
            regs[k[0]][int(k[1:])] = list(v)
        for op, args in self.main:
            sat = "_sat" in op
            base = op.split("_")[0]
            if base == "texkill":
                v = self._opnd(args[0], regs["r"], c, regs)
                if any(x < 0 for x in v[:3]):
                    return None
                continue
            if base == "texld":
                coord = self._opnd(args[1], regs["r"], c, regs)
                s = int(args[2][1:])
                res = list(sampler(s, coord[0], coord[1]))
            else:
                vals = [self._opnd(a, regs["r"], c, regs) for a in args[1:]]
                res = self._compute(base, vals, args)
            if sat:
                res = [0.0 if x < 0 else 1.0 if x > 1 else x for x in res]
            self._write(args[0], res, regs["r"], regs["o"])
        return regs["o"].get(0)

    def _opnd(self, a, temps, consts, regs, pre=False):
        if a.startswith("("):  # preshader literal: (x) or (x, y, z, w)
            vals = [float(x) for x in a.strip("()").split(",")]
            return (vals + [vals[-1]] * 4)[:4]
        m = _OPND.match(a)
        if not m:
            raise ValueError(f"operand {a!r}")
        neg, kind, idx, sw = m.groups()
        idx = int(idx) if idx else 0
        if kind == "r":
            src = temps.get(idx, [NAN] * 4)
        elif kind == "c":
            src = consts.get(idx, [0.0] * 4)
        elif kind in ("t", "v") and regs is not None:
            src = regs[kind].get(idx, [NAN] * 4)
        else:
            raise ValueError(f"operand {a!r}")
        v = [src[k] for k in _swz(sw)]
        if neg:
            v = [-x for x in v]
        return v

    def _write(self, dst, res, temps, outs, pre=False):
        m = _OPND.match(dst)
        _, kind, idx, mk = m.groups()
        idx = int(idx) if idx else 0
        if pre and kind == "c":
            tgt = outs.setdefault(idx, [0.0] * 4)
        elif kind == "r":
            tgt = temps.setdefault(idx, [NAN] * 4)
        elif kind == "oC":
            tgt = outs.setdefault(idx, [0.0] * 4)
        else:
            raise ValueError(f"destination {dst!r}")
        for k in _mask(mk):
            tgt[k] = res[k]

    @staticmethod
    def _compute(op, v, args):
        a = v[0] if v else None
        b = v[1] if len(v) > 1 else None
        c = v[2] if len(v) > 2 else None
        if op == "mov":
            return a
        if op == "neg":
            return [-x for x in a]
        if op == "add":
            return [a[i] + b[i] for i in range(4)]
        if op == "sub":
            return [a[i] - b[i] for i in range(4)]
        if op == "mul":
            return [a[i] * b[i] for i in range(4)]
        if op == "mad":
            return [a[i] * b[i] + c[i] for i in range(4)]
        if op == "min":
            return [min(a[i], b[i]) for i in range(4)]
        if op == "max":
            return [max(a[i], b[i]) for i in range(4)]
        if op == "cmp":
            return [b[i] if a[i] >= 0 else c[i] for i in range(4)]
        if op == "lrp":
            return [a[i] * b[i] + (1 - a[i]) * c[i] for i in range(4)]
        if op == "dp2add":
            return [a[0] * b[0] + a[1] * b[1] + c[0]] * 4
        if op == "dp3":
            return [a[0] * b[0] + a[1] * b[1] + a[2] * b[2]] * 4
        if op == "dp4":
            return [sum(a[i] * b[i] for i in range(4))] * 4
        if op == "rcp":
            return [(1.0 / a[0]) if a[0] != 0 else math.inf] * 4
        if op == "rsq":
            return [(1.0 / math.sqrt(abs(a[0]))) if a[0] != 0 else math.inf] * 4
        if op == "exp":
            return [2.0 ** a[0]] * 4
        if op == "log":
            return [math.log2(abs(a[0])) if a[0] != 0 else -math.inf] * 4
        if op == "pow":
            return [abs(a[0]) ** b[0]] * 4
        if op == "frc":
            return [x - math.floor(x) for x in a]
        if op == "abs":
            return [abs(x) for x in a]
        if op == "sincos":
            return [math.cos(a[0]), math.sin(a[0]), 0.0, 0.0]
        raise NotImplementedError(f"ps_2_0 op {op}")
