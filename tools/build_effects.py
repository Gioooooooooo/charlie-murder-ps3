#!/usr/bin/env python3
"""Turn the game's Xbox 360 effects into programs the XNA layer loads (docs/BOOT.md).

For every Content/fx/*.xnb this writes, next to the converter's output (<out>/fx/):

  <name>.fcg     Cg fragment program from content/xenos2cg.py (the RSX path)
  <name>.fpo     the same compiled by PSL1GHT's cgcomp (--cgcomp, through WSL)
  <name>.glsl    a GLSL 1.20 form of the same program for the PC (OpenGL) backend
  <name>.params  how the XNA Effect maps its parameters onto the program constants:
                   map <parameter> <element> <constant>
                   default <constant> <x> <y> <z> <w>
                 (scalar parameters live in .x of a Xenos float4 register, arrays in
                 consecutive registers; bool parameters are float constants 0 / 1)

Each output is a new file that takes the old one's place, because the old one can be linked into a player's
folder for the browser. The outputs are derived from the game and stay outside the repository.

    python tools/build_effects.py --game <extracted>/Content --out <converter output> [--cgcomp]
"""
from __future__ import annotations

import argparse
import os
import re
import shlex
import subprocess
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))

import content  # noqa: E402
from content import effect, xenos2cg  # noqa: E402


def write(path, text):
    with open(path + ".tmp", "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    os.replace(path + ".tmp", path)


def param_defaults(fx):
    """name -> (typedef, flat list of default values) for numeric parameters."""
    out = {}
    for p in fx.parameters:
        v = p.value
        if isinstance(v, list) and v and all(isinstance(x, (int, float)) for x in v):
            out[p.name] = (p.typedef, [float(x) for x in v])
    return out


def register_value(td, values, element):
    """The float4 a Xenos register holds for one element (array entry / matrix row) of a parameter."""
    cols = max(1, td.columns)
    start = element * cols
    chunk = values[start:start + cols]
    return (chunk + [0.0, 0.0, 0.0, 0.0])[:4]


CG_TO_GLSL = [
    (r"\bfloat4\b", "vec4"), (r"\bfloat3\b", "vec3"), (r"\bfloat2\b", "vec2"),
    (r"\btex2D\(", "texture2D("), (r"\bfrac\(", "fract("), (r"\blerp\(", "mix("),
    (r"\bsaturate\(([^()]*)\)", r"clamp(\1, 0.0, 1.0)"), (r"\brsqrt\(", "inversesqrt("),
]


def cg_to_glsl(src: str, meta: dict) -> str:
    """GLSL 1.20 for cmgfx's PC backend: uniforms become globals, uv comes from v_tex,
    the result goes to gl_FragColor, sampler units are declared with //!unit lines."""
    m = re.search(r"void main\((.*?)\)\s*\{", src, re.S)
    if not m:
        raise ValueError("no main() in the Cg source")
    params = [p.strip() for p in m.group(1).split(",")]
    body = src[m.end():]
    body = body[:body.rstrip().rfind("}")]
    head = ["#version 120"]
    decls = []
    for p in params:
        if p.startswith("float2 uv"):
            continue
        if p.startswith("out "):
            continue
        mm = re.match(r"uniform (sampler2D|float4|float) (\w+)(?:\s*:\s*TEXUNIT(\d+))?", p)
        if not mm:
            raise ValueError("unexpected parameter: " + p)
        t, name, unit = mm.groups()
        if t == "sampler2D":
            head.append(f"//!unit {name} {unit}")
            decls.append(f"uniform sampler2D {name};")
        else:
            decls.append(f"uniform {'vec4' if t == 'float4' else 'float'} {name};")
    out = "\n".join(head + decls + ["varying vec2 v_tex;", "varying vec4 v_color;", "void main()", "{",
                                    "  vec2 uv = v_tex;", "  vec4 oC0;"]) + "\n" + body + "  gl_FragColor = oC0;\n}\n"
    for pat, rep in CG_TO_GLSL:
        out = re.sub(pat, rep, out)
    # Cg compares and selects vectors component-wise ((a > b) ? c : d with float4 operands, the
    # cnd*/set* instructions); GLSL needs the relational functions and mix().
    term = r"(vec4\([^()]*\)|\([^()]*\))"
    rel = {">": "greaterThan", ">=": "greaterThanEqual", "==": "equal", "!=": "notEqual"}
    out = re.sub(r"\(\s*" + term + r"\s*(>=|>|==|!=)\s*" + term + r"\s*\?\s*" + term + r"\s*:\s*" + term + r"\s*\)",
                 lambda m: f"mix({m.group(5)}, {m.group(4)}, vec4({rel[m.group(2)]}({m.group(1)}, {m.group(3)})))", out)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True, help="the extracted Content folder (with fx/*.xnb)")
    ap.add_argument("--out", required=True, help="the converter output folder (Content/ of the title folder)")
    ap.add_argument("--cgcomp", action="store_true", help="also compile the Cg programs with cgcomp in WSL")
    ap.add_argument("--distro", default="Arch")
    a = ap.parse_args()

    src_dir = os.path.join(a.game, "fx")
    out_dir = os.path.join(a.out, "fx")
    os.makedirs(out_dir, exist_ok=True)
    done = []
    for f in sorted(os.listdir(src_dir)):
        if not f.endswith(".xnb"):
            continue
        name = f[:-4]
        fx = content.load_xnb(os.path.join(src_dir, f))[1]
        blobs = list(fx.shader_blobs())
        if len(blobs) != 1:
            print(f"{name}: {len(blobs)} shaders, skipped")
            continue
        sh = effect.parse_shader_container(blobs[0][3])
        try:
            cg, meta = xenos2cg.translate(sh, name=name)
        except Exception as ex:  # noqa: BLE001
            print(f"{name}: not translated ({ex})")
            continue
        if meta.get("loops"):
            print(f"{name}: runtime loop counts {list(meta['loops'])} are not mapped yet, skipped")
            continue
        defaults = param_defaults(fx)
        lines = [f"# {name}: generated by tools/build_effects.py"]
        for kind in ("uniforms", "bools"):
            for const, ref in sorted(meta.get(kind, {}).items()):
                if not ref:
                    continue
                pname, el = ref["param"], ref.get("element", 0)
                lines.append(f"map {pname} {el} {const}")
                if pname in defaults:
                    td, vals = defaults[pname]
                    v = register_value(td, vals, el)
                    if kind == "bools":
                        v = [1.0 if v[0] else 0.0, 0.0, 0.0, 0.0]
                    lines.append("default {} {}".format(const, " ".join(repr(float(x)) for x in v)))
        base = os.path.join(out_dir, name)
        write(base + ".fcg", cg)
        write(base + ".glsl", cg_to_glsl(cg, meta))
        write(base + ".params", "\n".join(lines) + "\n")
        done.append(name)
        print(f"{name}: {len(meta.get('uniforms', {}))} constants, {len(meta.get('bools', {}))} bools, "
              f"{len(meta.get('samplers', {}))} samplers")

    if a.cgcomp and done:
        d = os.path.abspath(out_dir)
        wsl_dir = "/mnt/" + d[0].lower() + d[2:].replace("\\", "/")
        # wsl.exe re-parses its command line, so bash reads the loop from its input
        script = ("export PS3DEV=/usr/local/ps3dev LD_LIBRARY_PATH=/usr/local/ps3dev/cg/lib64\n"
                  "bad=0\ncd " + shlex.quote(wsl_dir) + " || exit 1\n"
                  "for n in " + " ".join(done) + "; do\n"
                  "  if timeout 120 $PS3DEV/bin/cgcomp -f -Wcg,-nofastprecision $n.fcg $n.fpo.tmp </dev/null >/dev/null 2>&1; "
                  "then mv -f $n.fpo.tmp $n.fpo; echo \"$n.fpo ok\"; else rm -f $n.fpo.tmp; echo \"$n.fpo FAILED\"; bad=1; fi\n"
                  "done\n"
                  "exit $bad\n")
        if subprocess.run(["wsl", "-d", a.distro, "-u", "root", "--", "bash", "-s"], input=script.encode()).returncode:
            sys.exit("not every effect could be compiled for the PS3")


if __name__ == "__main__":
    main()
