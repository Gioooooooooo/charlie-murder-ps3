"""Verification against the PC build ("oracle").

The oracle is a private folder holding the Steam PC build's XNBs decoded with the `xnb` npm
package (xnb.js): one PNG per Texture2D (first mip level only) plus a JSON with the header,
type readers and non-pixel content. It is never published; only pass/fail numbers are.

xnb.js writes *un-premultiplied* pixels: after decoding it does, per pixel,

    inv = 255 / a
    c'  = min(ceil(c * inv), 255)        (JS doubles; a == 0 gives NaN -> 0 for c == 0,
                                          Infinity -> 255 for c > 0; stored to a Uint8Array)

so `xnbjs_view()` applies exactly that to our decoded pixels before comparing. DXT pixels are
decoded with the same rounding as xnb.js (see texture.py), so a correct 360 decoder must match
the oracle byte for byte.
"""
from __future__ import annotations

import json
import math
import os

from . import texture

_ceil = math.ceil


def _unpremul_px(p: bytes) -> bytes:
    r, g, b, a = p
    if a == 0:
        return bytes((0 if r == 0 else 255, 0 if g == 0 else 255, 0 if b == 0 else 255, 0))
    if a == 255:
        return bytes(p)
    inv = 255 / a
    return bytes((min(_ceil(r * inv), 255), min(_ceil(g * inv), 255), min(_ceil(b * inv), 255), a))


def xnbjs_view(rgba: bytes) -> bytes:
    """Un-premultiply like xnb.js (for RGBA8 already decoded)."""
    cache = {}
    out = bytearray(len(rgba))
    for i in range(0, len(rgba) - 3, 4):
        p = rgba[i:i + 4]
        q = cache.get(p)
        if q is None:
            q = cache[p] = _unpremul_px(p)
        out[i:i + 4] = q
    return bytes(out)


def texture_oracle_rgba(tex: "texture.Texture2D", level: int = 0) -> bytes:
    """Our decode of `tex`, transformed exactly like the oracle PNGs."""
    w, h = tex.level_dims(level)
    data = tex.pc_level(level)
    if tex.format in (4, 5, 6):
        fmt = tex.format
        return texture.decode_dxt(fmt, w, h, data,
                                  block_fn=lambda b: [_unpremul_px(p) for p in texture.decode_block(fmt, b)])
    return xnbjs_view(texture.decode_rgba(tex.format, w, h, data))


def load_png_rgba(path: str):
    from PIL import Image
    with Image.open(path) as im:
        im = im.convert("RGBA")
        return im.size, im.tobytes()


def compare_rgba(size, ours: bytes, theirs: bytes) -> dict:
    """Exact match, or pixel/channel error statistics."""
    if ours == theirs:
        return {"exact": True, "pixels": size[0] * size[1], "diff_pixels": 0, "max_err": 0, "mean_err": 0.0}
    from PIL import Image, ImageChops, ImageStat
    a = Image.frombytes("RGBA", size, ours)
    b = Image.frombytes("RGBA", size, theirs)
    d = ImageChops.difference(a, b)
    ext = d.getextrema()
    stat = ImageStat.Stat(d)
    # count differing pixels: max over channels > 0
    r, g, bl, al = d.split()
    m = ImageChops.lighter(ImageChops.lighter(r, g), ImageChops.lighter(bl, al))
    hist = m.histogram()
    diff_pixels = size[0] * size[1] - hist[0]
    return {
        "exact": False,
        "pixels": size[0] * size[1],
        "diff_pixels": diff_pixels,
        "max_err": max(e[1] for e in ext),
        "mean_err": sum(stat.mean) / 4.0,  # mean absolute channel error over all pixels
    }


def oracle_json(oracle_root: str, rel_noext: str):
    p = os.path.join(oracle_root, rel_noext + ".json")
    if not os.path.exists(p):
        return None
    with open(p, encoding="utf-8") as f:
        return json.load(f)
