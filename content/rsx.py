"""RSX (PS3 GPU) texture output: GCM formats, swizzled/linear layout and the .rsxt file.

Input is a texture level in PC (D3D9, little-endian) byte order, which is what
`texture.Texture2D.pc_level()` returns after the Xbox 360 endian swap.

GCM texture formats used (values of CELL_GCM_TEXTURE_* in the PS3 SDK / PSL1GHT headers):

    XNA SurfaceFormat   GCM format                      bytes in RSX memory
    Color     (0)       A8R8G8B8            0x85        A R G B   (one big-endian ARGB word)
    Bgr565    (1)       R5G6B5              0x84        16-bit word, big-endian
    Bgra5551  (2)       A1R5G5B5            0x82        16-bit word, big-endian
    Bgra4444  (3)       A4R4G4B4            0x83        16-bit word, big-endian
    Dxt1      (4)       COMPRESSED_DXT1     0x86        8-byte blocks, same bytes as D3D9
    Dxt3      (5)       COMPRESSED_DXT23    0x87        16-byte blocks, same bytes as D3D9
    Dxt5      (6)       COMPRESSED_DXT45    0x88        16-byte blocks, same bytes as D3D9
    Alpha8    (12)      B8                  0x81        1 byte (sample with a remap A<-B)

The layout flag is OR-ed into the format byte: CELL_GCM_TEXTURE_LN (0x20) for linear
(pitch-addressed) data, 0 for swizzled. CELL_GCM_TEXTURE_UN (0x40, unnormalized coordinates) is
never set.

Layouts
-------
* swizzled ("SZ"): only for power-of-two width and height and uncompressed formats. Texel
  (x, y) of a level of size w x h lives at element index `swizzle_index(x, y, w, h)`: the
  bits of x and y are interleaved starting with x at bit 0 (x0 y0 x1 y1 ...) while both
  coordinates still have bits; the remaining high bits of the larger dimension follow in
  order. Each mip level is swizzled on its own and levels are packed back to back.
* linear ("LN"): rows of `pitch` bytes. For block-compressed formats a "row" is a row of
  4x4 blocks. All mip levels share the level-0 pitch (RSX linear textures have a single pitch
  register), so smaller levels are padded to that pitch. DXT data is always written linear.

These rules are those of the RSX as implemented by RPCS3; they have not been checked on real
hardware by this project yet.

.rsxt file (all fields big-endian, header 32 bytes, data follows):

    0   char[4] 'RSXT'
    4   u16     version (1)
    6   u16     header size (32)
    8   u8      gcm format (with LN flag)
    9   u8      mip level count
    10  u8      dimension (2)
    11  u8      flags: bit 0 = swizzled, bit 1 = alpha is premultiplied (XNA content default)
    12  u16     width
    14  u16     height
    16  u32     pitch in bytes (0 when swizzled)
    20  u32     remap (CELL_GCM texture remap word, 0xAAE4 = identity ARGB)
    24  u32     data size in bytes
    28  u32     XNA SurfaceFormat of the source
    32  data    level 0, level 1, ...
"""
from __future__ import annotations

import struct
from dataclasses import dataclass

GCM_B8 = 0x81
GCM_A1R5G5B5 = 0x82
GCM_A4R4G4B4 = 0x83
GCM_R5G6B5 = 0x84
GCM_A8R8G8B8 = 0x85
GCM_DXT1 = 0x86
GCM_DXT23 = 0x87
GCM_DXT45 = 0x88
GCM_LN = 0x20
GCM_UN = 0x40

# CELL_GCM_TEXTURE_REMAP_*: FROM_A=0 FROM_R=1 FROM_G=2 FROM_B=3; ZERO=0 ONE=1 REMAP=2
REMAP_IDENTITY = (2 << 14) | (2 << 12) | (2 << 10) | (2 << 8) | (3 << 6) | (2 << 4) | (1 << 2) | 0
# Alpha8 stored as B8: output alpha from B, colour channels forced to one.
REMAP_ALPHA8 = (2 << 14) | (1 << 12) | (1 << 10) | (1 << 8) | (3 << 6) | (3 << 4) | (3 << 2) | 3

# XNA SurfaceFormat -> (gcm format, block size in texels, bytes per element)
GCM_FORMATS = {
    0: (GCM_A8R8G8B8, 1, 4),
    1: (GCM_R5G6B5, 1, 2),
    2: (GCM_A1R5G5B5, 1, 2),
    3: (GCM_A4R4G4B4, 1, 2),
    4: (GCM_DXT1, 4, 8),
    5: (GCM_DXT23, 4, 16),
    6: (GCM_DXT45, 4, 16),
    12: (GCM_B8, 1, 1),
}
MAGIC = b"RSXT"
HEADER = struct.Struct(">4sHHBBBBHHIIII")


class RsxError(Exception):
    pass


def is_pow2(v: int) -> bool:
    return v > 0 and v & (v - 1) == 0


def swizzle_index(x: int, y: int, w: int, h: int) -> int:
    """Element index of (x, y) in a swizzled w x h (power-of-two) surface."""
    idx = 0
    bit = 0
    lw = w.bit_length() - 1
    lh = h.bit_length() - 1
    i = 0
    while i < lw or i < lh:
        if i < lw:
            idx |= ((x >> i) & 1) << bit
            bit += 1
        if i < lh:
            idx |= ((y >> i) & 1) << bit
            bit += 1
        i += 1
    return idx


def _swizzle_tables(w, h):
    """Per-column and per-row partial indices: index(x, y) = xs[x] | ys[y]."""
    xs = [swizzle_index(x, 0, w, h) for x in range(w)]
    ys = [swizzle_index(0, y, w, h) for y in range(h)]
    return xs, ys


def swizzle(data: bytes, w: int, h: int, bpp: int) -> bytes:
    """Linear (tight rows) -> swizzled."""
    if not (is_pow2(w) and is_pow2(h)):
        raise RsxError("swizzled layout needs power-of-two dimensions")
    xs, ys = _swizzle_tables(w, h)
    out = bytearray(w * h * bpp)
    for y in range(h):
        yb = ys[y]
        row = y * w * bpp
        for x in range(w):
            d = (yb | xs[x]) * bpp
            s = row + x * bpp
            out[d:d + bpp] = data[s:s + bpp]
    return bytes(out)


def unswizzle(data: bytes, w: int, h: int, bpp: int) -> bytes:
    xs, ys = _swizzle_tables(w, h)
    out = bytearray(w * h * bpp)
    for y in range(h):
        yb = ys[y]
        row = y * w * bpp
        for x in range(w):
            s = (yb | xs[x]) * bpp
            d = row + x * bpp
            out[d:d + bpp] = data[s:s + bpp]
    return bytes(out)


# --- element conversion PC (little-endian D3D9) -> RSX ------------------------------------------

def rgba_to_argb(b: bytes) -> bytes:
    """XNA Color is stored R,G,B,A in memory on the PC; A8R8G8B8 on the RSX is A,R,G,B."""
    n = len(b) & ~3
    a = bytearray(n)
    a[0::4], a[1::4], a[2::4], a[3::4] = b[3:n:4], b[0:n:4], b[1:n:4], b[2:n:4]
    return bytes(a)


def argb_to_rgba(b: bytes) -> bytes:
    n = len(b) & ~3
    a = bytearray(n)
    a[0::4], a[1::4], a[2::4], a[3::4] = b[1:n:4], b[2:n:4], b[3:n:4], b[0:n:4]
    return bytes(a)


def _swap16(b: bytes) -> bytes:
    n = len(b) & ~1
    a = bytearray(b[:n])
    a[0::2], a[1::2] = b[1:n:2], b[0:n:2]
    return bytes(a)


def element_convert(fmt: int, data: bytes) -> bytes:
    if fmt == 0:
        return rgba_to_argb(data)
    if fmt in (1, 2, 3):
        return _swap16(data)          # 16-bit words little-endian -> big-endian
    return bytes(data)                # DXT blocks and Alpha8: byte-identical


def element_unconvert(fmt: int, data: bytes) -> bytes:
    if fmt == 0:
        return argb_to_rgba(data)
    if fmt in (1, 2, 3):
        return _swap16(data)
    return bytes(data)


# --- whole texture -------------------------------------------------------------------------------

@dataclass
class RsxTexture:
    xna_format: int
    gcm_format: int        # including the LN flag
    width: int
    height: int
    levels: int
    swizzled: bool
    pitch: int
    remap: int
    data: bytes
    premultiplied: bool = True

    def to_bytes(self) -> bytes:
        flags = (1 if self.swizzled else 0) | (2 if self.premultiplied else 0)
        return HEADER.pack(MAGIC, 1, HEADER.size, self.gcm_format, self.levels, 2, flags,
                           self.width, self.height, self.pitch, self.remap, len(self.data),
                           self.xna_format) + self.data


def _dims(w, h, i):
    return max(1, w >> i), max(1, h >> i)


def build(xna_format: int, width: int, height: int, pc_levels, layout: str = "auto",
          premultiplied: bool = True) -> RsxTexture:
    """pc_levels: level byte strings in PC order. layout: 'auto', 'linear' or 'swizzle'."""
    if xna_format not in GCM_FORMATS:
        raise RsxError(f"no GCM format for SurfaceFormat {xna_format}")
    gcm, bw, bpe = GCM_FORMATS[xna_format]
    can_swizzle = bw == 1 and is_pow2(width) and is_pow2(height)
    if layout == "swizzle" and not can_swizzle:
        raise RsxError("swizzled layout needs an uncompressed power-of-two texture")
    swz = can_swizzle if layout == "auto" else layout == "swizzle"
    out = bytearray()
    pitch = 0
    if not swz:
        pitch = ((width + bw - 1) // bw) * bpe
    for i, lvl in enumerate(pc_levels):
        w, h = _dims(width, height, i)
        cols, rows = (w + bw - 1) // bw, (h + bw - 1) // bw
        row_bytes = cols * bpe
        if len(lvl) < rows * row_bytes:
            raise RsxError(f"level {i} too short: {len(lvl)} < {rows * row_bytes}")
        conv = element_convert(xna_format, lvl[:rows * row_bytes])
        if swz:
            out += swizzle(conv, w, h, bpe)
        elif row_bytes == pitch:
            out += conv
        else:
            pad = b"\0" * (pitch - row_bytes)
            for r in range(rows):
                out += conv[r * row_bytes:(r + 1) * row_bytes] + pad
    remap = REMAP_ALPHA8 if xna_format == 12 else REMAP_IDENTITY
    return RsxTexture(xna_format, gcm | (0 if swz else GCM_LN), width, height, len(pc_levels),
                      swz, pitch, remap, bytes(out), premultiplied)


def parse(blob: bytes) -> RsxTexture:
    (magic, ver, hsize, gcm, levels, dim, flags, w, h, pitch, remap, size,
     xfmt) = HEADER.unpack_from(blob, 0)
    if magic != MAGIC or ver != 1:
        raise RsxError("not an RSXT v1 file")
    data = blob[hsize:hsize + size]
    if len(data) != size:
        raise RsxError("truncated RSXT data")
    return RsxTexture(xfmt, gcm, w, h, levels, bool(flags & 1), pitch, remap, data,
                      bool(flags & 2))


def to_pc_levels(t: RsxTexture):
    """Inverse of build(): the level bytes in PC order (for verification)."""
    gcm, bw, bpe = GCM_FORMATS[t.xna_format]
    levels = []
    pos = 0
    for i in range(t.levels):
        w, h = _dims(t.width, t.height, i)
        cols, rows = (w + bw - 1) // bw, (h + bw - 1) // bw
        row_bytes = cols * bpe
        if t.swizzled:
            n = w * h * bpe
            lin = unswizzle(t.data[pos:pos + n], w, h, bpe)
            pos += n
        else:
            lin = b"".join(t.data[pos + r * t.pitch:pos + r * t.pitch + row_bytes] for r in range(rows))
            pos += rows * t.pitch
        levels.append(element_unconvert(t.xna_format, lin))
    return levels
