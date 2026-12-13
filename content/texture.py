"""Texture2D reader for Xbox 360 XNBs, pixel decoders and PNG output.

Texture2DReader payload (little-endian header, as on the PC):

    i32  SurfaceFormat
    u32  width, u32 height
    u32  level count
    per level: u32 byte size, then the level's bytes

On the Xbox 360 target the level bytes are the *linear* (untiled) image in the Xenos'
big-endian element order: 8-in-16 swapped for DXT and 16-bit formats, 8-in-32 swapped for
32-bit formats. `Texture2D.pc_levels()` undoes that and returns the bytes the PC build
stores; the decoded level 0 of every texture that has a PC oracle PNG is compared pixel for
pixel by tools/convert_content.py --verify (results in docs/CONTENT.md).
"""
from __future__ import annotations

import math
import struct
import zlib
from dataclasses import dataclass, field

from . import xenos
from .xnb import type_reader

# XNA 4.0 Microsoft.Xna.Framework.Graphics.SurfaceFormat
SURFACE_FORMATS = {
    0: "Color", 1: "Bgr565", 2: "Bgra5551", 3: "Bgra4444", 4: "Dxt1", 5: "Dxt3", 6: "Dxt5",
    7: "NormalizedByte2", 8: "NormalizedByte4", 9: "Rgba1010102", 10: "Rg32", 11: "Rgba64",
    12: "Alpha8", 13: "Single", 14: "Vector2", 15: "Vector4", 16: "HalfSingle",
    17: "HalfVector2", 18: "HalfVector4", 19: "HdrBlendable",
}

# format -> (block width/height in texels, bytes per block or texel, 360 endian swap)
# The swap follows the element size. Formats marked verified occur in this game and were
# checked against the PC build; the others follow the same rule but are not exercised.
FORMAT_LAYOUT = {
    0: (1, 4, "8in32"),    # Color: R8G8B8A8 bytes on PC (D3DFMT_A8B8G8R8); verified
    1: (1, 2, "8in16"),    # Bgr565
    2: (1, 2, "8in16"),    # Bgra5551
    3: (1, 2, "8in16"),    # Bgra4444
    4: (4, 8, "8in16"),    # Dxt1; verified
    5: (4, 16, "8in16"),   # Dxt3
    6: (4, 16, "8in16"),   # Dxt5; verified
    7: (1, 2, "8in16"),    # NormalizedByte2
    8: (1, 4, "8in32"),    # NormalizedByte4
    9: (1, 4, "8in32"),    # Rgba1010102
    10: (1, 4, "8in16"),   # Rg32 (2 x u16)
    11: (1, 8, "8in16"),   # Rgba64 (4 x u16)
    12: (1, 1, None),      # Alpha8
    13: (1, 4, "8in32"),   # Single
    14: (1, 8, "8in32"),   # Vector2
    15: (1, 16, "8in32"),  # Vector4
    16: (1, 2, "8in16"),   # HalfSingle
    17: (1, 4, "8in16"),   # HalfVector2
    18: (1, 8, "8in16"),   # HalfVector4
}


def level_size(fmt: int, width: int, height: int) -> int:
    bw, bpb, _ = FORMAT_LAYOUT[fmt]
    return ((width + bw - 1) // bw) * ((height + bw - 1) // bw) * bpb


def xbox_to_pc(fmt: int, width: int, height: int, data: bytes, tiled: bool = False) -> bytes:
    """One Xbox 360 texture level -> PC (D3D9) byte order: optional Xenos untiling (in
    elements = texels or 4x4 blocks), then the 8-in-16 / 8-in-32 endian swap."""
    bw, bpb, swap = FORMAT_LAYOUT[fmt]
    if tiled:
        ew, eh = (width + bw - 1) // bw, (height + bw - 1) // bw
        need = xenos.tiled_size(ew, eh, bpb)
        if len(data) < need:
            raise ValueError(f"tiled level needs {need} bytes, have {len(data)}")
        data = xenos.untile(data, ew, eh, bpb)
    return xenos.endian_swap(data, swap)


@dataclass
class Texture2D:
    format: int
    width: int
    height: int
    levels: list = field(default_factory=list)   # raw level bytes as stored in the XNB
    platform: str = "x"

    @property
    def format_name(self) -> str:
        return SURFACE_FORMATS.get(self.format, f"Unknown{self.format}")

    def level_dims(self, i: int):
        return max(1, self.width >> i), max(1, self.height >> i)

    def pc_level(self, i: int = 0, tiled: bool = False) -> bytes:
        """Level i in PC (D3D9, little-endian) byte order.

        tiled=True treats the stored level as Xenos-tiled (32x32-element tiles, padded) and
        untiles it first. The XNBs of this game are linear, so the default is False; the
        option exists for tiled sources (GPU memory dumps, other titles) and for the tests'
        negative control."""
        data = self.levels[i]
        if self.platform != "x":
            return data
        return xbox_to_pc(self.format, *self.level_dims(i), data, tiled)

    def pc_levels(self):
        return [self.pc_level(i) for i in range(len(self.levels))]

    def rgba(self, i: int = 0) -> bytes:
        w, h = self.level_dims(i)
        return decode_rgba(self.format, w, h, self.pc_level(i))


@type_reader("Texture2DReader")
def read_texture2d(ctx, info) -> Texture2D:
    r = ctx.r
    fmt, w, h, n = r.i32(), r.u32(), r.u32(), r.u32()
    t = Texture2D(fmt, w, h, platform=ctx.xnb.platform)
    for i in range(n):
        size = r.u32()
        t.levels.append(r.bytes(size))
    return t


# ---------------------------------------------------------------------------------------------
# Pixel decoders (input: PC byte order). Output: RGBA8 bytes, alpha as stored (XNA content is
# normally premultiplied).
#
# DXT rounding follows the PC oracle's decoder (the 'xnb' npm package, a libsquish port):
# 565 -> 888 by bit replication, then c2 = floor(c0*(1-1/3) + c1*(1/3)), c3 = floor(c0*(1-2/3)
# + c1*(2/3)) in IEEE doubles; DXT1 3-colour mode uses floor((c0 + c1) * 0.5) and transparent
# black; DXT5 alpha codes floor(((n-i)*a0 + i*a1)/n). GPUs round slightly differently, so this
# is a reference decode for verification, not a statement about hardware output.
# ---------------------------------------------------------------------------------------------

_E5 = [(v << 3) | (v >> 2) for v in range(32)]
_E6 = [(v << 2) | (v >> 4) for v in range(64)]
_T13 = 1 / 3
_T23 = 2 / 3


def _palette(c0: int, c1: int, dxt1: bool):
    r0, g0, b0 = _E5[c0 >> 11], _E6[(c0 >> 5) & 63], _E5[c0 & 31]
    r1, g1, b1 = _E5[c1 >> 11], _E6[(c1 >> 5) & 63], _E5[c1 & 31]
    p0 = bytes((r0, g0, b0, 255))
    p1 = bytes((r1, g1, b1, 255))
    fl = math.floor
    if dxt1 and c0 <= c1:
        p2 = bytes((fl(r0 * 0.5 + r1 * 0.5), fl(g0 * 0.5 + g1 * 0.5), fl(b0 * 0.5 + b1 * 0.5), 255))
        return p0, p1, p2, b"\0\0\0\0"
    a, b = 1 - _T13, _T13
    p2 = bytes((fl(r0 * a + r1 * b), fl(g0 * a + g1 * b), fl(b0 * a + b1 * b), 255))
    a, b = 1 - _T23, _T23
    p3 = bytes((fl(r0 * a + r1 * b), fl(g0 * a + g1 * b), fl(b0 * a + b1 * b), 255))
    return p0, p1, p2, p3


def _alpha_codes(a0: int, a1: int):
    if a0 <= a1:
        return [a0, a1] + [math.floor(((5 - i) * a0 + i * a1) / 5) for i in range(1, 5)] + [0, 255]
    return [a0, a1] + [math.floor(((7 - i) * a0 + i * a1) / 7) for i in range(1, 7)]


def decode_block(fmt: int, blk: bytes) -> list:
    """Decode one 4x4 DXT block (PC byte order) to 16 RGBA pixels (bytes of 4)."""
    if fmt == 4:
        c0, c1, idx = struct.unpack("<HHI", blk)
        pal = _palette(c0, c1, True)
        return [pal[(idx >> (2 * i)) & 3] for i in range(16)]
    c0, c1, idx = struct.unpack_from("<HHI", blk, 8)
    pal = _palette(c0, c1, False)
    rgb = [pal[(idx >> (2 * i)) & 3][:3] for i in range(16)]
    if fmt == 6:
        codes = _alpha_codes(blk[0], blk[1])
        bits = int.from_bytes(blk[2:8], "little")
        alphas = [codes[(bits >> (3 * i)) & 7] for i in range(16)]
    else:  # Dxt3
        alphas = []
        for q in blk[:8]:
            lo, hi = q & 15, q & 0xF0
            alphas += [lo | (lo << 4), hi | (hi >> 4)]
    return [rgb[i] + bytes((alphas[i],)) for i in range(16)]


def decode_dxt(fmt: int, width: int, height: int, data: bytes, block_fn=None) -> bytes:
    """DXT1/3/5 -> RGBA8. Identical blocks are decoded once (sprites have many)."""
    bs = 8 if fmt == 4 else 16
    bw, bh = (width + 3) // 4, (height + 3) // 4
    if len(data) < bw * bh * bs:
        raise ValueError(f"DXT data too short: {len(data)} < {bw * bh * bs}")
    block_fn = block_fn or (lambda b: decode_block(fmt, b))
    cache = {}
    stride = width * 4
    out = bytearray(stride * height)
    full_w = width - (width % 4)
    for by in range(bh):
        y0 = by * 4
        rows = min(4, height - y0)
        # rows of this block row, built as lists of 16-byte (or shorter) pieces
        pieces = [[], [], [], []]
        base = by * bw * bs
        for bx in range(bw):
            o = base + bx * bs
            blk = data[o:o + bs]
            rowsb = cache.get(blk)
            if rowsb is None:
                px = block_fn(blk)
                rowsb = [b"".join(px[r * 4:r * 4 + 4]) for r in range(4)]
                cache[blk] = rowsb
            for r in range(rows):
                pieces[r].append(rowsb[r])
        for r in range(rows):
            line = b"".join(pieces[r])
            if width != bw * 4:
                line = line[:stride]
            out[(y0 + r) * stride:(y0 + r + 1) * stride] = line
    return bytes(out)


def _decode_16(data: bytes, fn) -> bytes:
    cache = {}
    out = bytearray()
    for (v,) in struct.iter_unpack("<H", data[:len(data) & ~1]):
        px = cache.get(v)
        if px is None:
            px = cache[v] = bytes(fn(v))
        out += px
    return bytes(out)


def _bgr565(v):
    return _E5[v >> 11], _E6[(v >> 5) & 63], _E5[v & 31], 255


def _bgra5551(v):
    return _E5[(v >> 10) & 31], _E5[(v >> 5) & 31], _E5[v & 31], 255 if v & 0x8000 else 0


def _bgra4444(v):
    return (((v >> 8) & 15) * 17, ((v >> 4) & 15) * 17, (v & 15) * 17, ((v >> 12) & 15) * 17)


def decode_rgba(fmt: int, width: int, height: int, data: bytes) -> bytes:
    """Decode one level (PC byte order) to RGBA8."""
    if fmt == 0:
        return bytes(data[:width * height * 4])
    if fmt in (4, 5, 6):
        return decode_dxt(fmt, width, height, data)
    if fmt == 1:
        return _decode_16(data, _bgr565)
    if fmt == 2:
        return _decode_16(data, _bgra5551)
    if fmt == 3:
        return _decode_16(data, _bgra4444)
    if fmt == 12:
        return b"".join(b"\xff\xff\xff" + bytes((a,)) for a in data[:width * height])
    raise NotImplementedError(f"decode of SurfaceFormat {SURFACE_FORMATS.get(fmt, fmt)}")


# ---------------------------------------------------------------------------------------------
# PNG writer (zlib only, so it works without Pillow; Pillow is used when available)
# ---------------------------------------------------------------------------------------------

def write_png(path: str, width: int, height: int, rgba: bytes) -> None:
    try:
        from PIL import Image  # noqa: F401
        Image.frombytes("RGBA", (width, height), rgba).save(path, optimize=False, compress_level=6)
        return
    except ImportError:
        pass
    stride = width * 4
    raw = b"".join(b"\0" + rgba[y * stride:(y + 1) * stride] for y in range(height))

    def chunk(tag, body):
        c = struct.pack(">I", len(body)) + tag + body
        return c + struct.pack(">I", zlib.crc32(tag + body) & 0xFFFFFFFF)

    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        f.write(chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)))
        f.write(chunk(b"IDAT", zlib.compress(raw, 6)))
        f.write(chunk(b"IEND", b""))
