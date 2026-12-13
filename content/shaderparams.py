"""Effect parameter values -> shader constant registers, for both platforms.

An XNA effect parameter is placed in shader registers according to the shader's constant
table (CTAB): `name -> register set (bool/int4/float4/sampler), first register, count`.
A float/floatN parameter fills the first N components of its register; an array uses one
register per element; a matrix one register per row. `bind_xenos` produces the float4
constants, bool constants and the sampler -> fetch-constant map for a Xenos shader;
`bind_d3d9` does the same for the PC build's ps_2_0 code (bools there are float constants
1.0 / 0.0, as the D3D9 effect framework sets them).
"""
from __future__ import annotations

import random


def _elements(value):
    """Normalise a parameter value to a list of elements, each a list of floats."""
    if isinstance(value, (bool, int, float)):
        return [[float(value)]]
    if value and isinstance(value[0], (list, tuple)):
        return [[float(x) for x in e] for e in value]
    return [[float(x) for x in value]]


def bind_xenos(constants, values: dict, kind: str = "ps"):
    """constants: effect.ShaderConstant list (Xenos CTAB). values: {param name: value}.
    Returns (float4 consts {reg: [4]}, bools {physical index: bool}, samplers {fetch const:
    param}, loops {physical loop constant: (count, start, step)}).

    The 256 bool and 32 loop constants are shared by both shader stages: a pixel shader's b<n>
    is bool constant 128 + n and its i<n> loop constant 16 + n (floor/thresh test bool 128 for
    `green` = b0; main.old loops on i16/i17 for LIGHT_MAX = i0 / BAND_MAX = i1). An int
    parameter used as a loop bound becomes (count = value, start = 0, step = 1), the D3D9
    `loop aL, i#` convention. Float constants are numbered per stage (c0 = the stage's first)."""
    f, b, s, loops = {}, {}, {}, {}
    bbase, ibase = (128, 16) if kind == "ps" else (0, 0)
    for c in constants:
        if c.register_set == 3:
            s[c.register_index] = c.name
            continue
        if c.name not in values:
            continue
        els = _elements(values[c.name])
        if c.register_set == 0:
            for i in range(c.register_count):
                if i < len(els):
                    b[bbase + c.register_index + i] = bool(els[i][0])
        elif c.register_set == 1:
            for i in range(c.register_count):
                if i < len(els):
                    loops[ibase + c.register_index + i] = (int(els[i][0]), 0, 1)
        elif c.register_set == 2:
            for i in range(c.register_count):
                if i < len(els):
                    v = (els[i] + [0.0, 0.0, 0.0, 0.0])[:4]
                    f[c.register_index + i] = v
    return f, b, s, loops


def bind_d3d9(regs: dict, values: dict):
    """regs: {name: (set letter 'c'/'b'/'i'/'s', index, size)} from the ps_2_0 text.
    Returns (float4 consts {reg: [4]}, samplers {sampler index: param name})."""
    f, s = {}, {}
    for name, (kind, idx, size) in regs.items():
        if kind == "s":
            s[idx] = name
            continue
        if name not in values or kind != "c":
            continue
        els = _elements(values[name])
        for i in range(size):
            if i < len(els):
                f[idx + i] = (els[i] + [0.0, 0.0, 0.0, 0.0])[:4]
    return f, s


# int parameters of this game's effects are loop bounds over arrays; their valid ranges
INT_RANGES = {"LIGHT_MAX": (0, 4), "BAND_MAX": (0, 2)}


def random_values(parameters, rng: random.Random, overrides=None):
    """Plausible random values for an effect's parameters (effect.Parameter list)."""
    out = {}
    for p in parameters:
        td = p.typedef
        if td.type in (10, 11, 12, 13, 14):        # samplers
            continue
        n = max(1, td.element_count)
        cols = max(1, td.columns) * max(1, td.rows)
        if td.type == 1:                            # bool
            out[p.name] = rng.random() < 0.5
            continue
        if td.type == 2:                            # int: loop bounds in this game
            out[p.name] = rng.randint(*INT_RANGES.get(p.name, (0, 2)))
            continue
        els = [[round(rng.uniform(-0.25, 1.25), 4) for _ in range(cols)] for _ in range(n)]
        out[p.name] = els if td.element_count else (els[0][0] if cols == 1 else els[0])
    if overrides:
        out.update(overrides)
    return out
