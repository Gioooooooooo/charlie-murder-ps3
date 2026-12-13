"""Xenos (Xbox 360 GPU) memory layout helpers: endian swaps and 2D texture tiling.

Endian swaps (GPUENDIAN / xenos::Endian in Xenia):

    k8in16  : swap the two bytes of every 16-bit word      AB CD -> BA DC
    k8in32  : reverse the four bytes of every 32-bit word  ABCD  -> DCBA
    k16in32 : swap the two 16-bit halves of every 32-bit word ABCD -> CDAB

Texture data on the 360 is stored in the GPU's big-endian element order: elements of 16 bits
(565/5551/4444, and DXT blocks, which are arrays of 16-bit words) use 8-in-16, elements of
32 bits (A8R8G8B8 "Color") use 8-in-32. Applying the swap gives the PC/D3D9 little-endian
layout byte for byte.

Tiling: the Xenos samples "tiled" textures in a 32x32-element macro-tile layout. The address
function below is the XDK's XGAddress2DTiledOffset as reproduced by several open-source tools
(and expressed in two halves, TiledOffset2DOuter/Inner, in Xenia's texture_address.h).
For block-compressed formats the coordinates are in 4x4 blocks and the "texel pitch" is the
block size in bytes. A tiled surface is padded to a multiple of 32 elements in both dimensions.

IMPORTANT for this game: the Texture2D data inside the Xbox 360 XNB files is *linear* (the
XNA runtime tiles it when it creates the GPU texture). Evidence (docs/CONTENT.md): every level
of all 487 textures has exactly the unpadded linear size, and linear + endian swap reproduces
the PC build's pixels exactly for 482 of 487 textures (the other 5 differ for content
reasons), while reading a 32-aligned texture as tiled does not match (negative control in
tests/content/test_texture.py). The tiling code is used through texture.xbox_to_pc(...,
tiled=True) for tiled sources.
"""
from __future__ import annotations


def swap8in16(b: bytes) -> bytes:
    n = len(b) & ~1
    a = bytearray(b)
    a[0:n:2], a[1:n:2] = b[1:n:2], b[0:n:2]
    return bytes(a)


def swap8in32(b: bytes) -> bytes:
    n = len(b) & ~3
    a = bytearray(b)
    a[0:n:4], a[1:n:4], a[2:n:4], a[3:n:4] = b[3:n:4], b[2:n:4], b[1:n:4], b[0:n:4]
    return bytes(a)


def swap16in32(b: bytes) -> bytes:
    n = len(b) & ~3
    a = bytearray(b)
    a[0:n:4], a[1:n:4], a[2:n:4], a[3:n:4] = b[2:n:4], b[3:n:4], b[0:n:4], b[1:n:4]
    return bytes(a)


SWAPS = {None: lambda b: bytes(b), "8in16": swap8in16, "8in32": swap8in32, "16in32": swap16in32}


def endian_swap(data: bytes, mode: str | None) -> bytes:
    return SWAPS[mode](data)


def _log2_bpp(texel_pitch: int) -> int:
    # XDK formula: 1->0, 2->1, 4->2, 8->3, 16->4
    return (texel_pitch >> 2) + ((texel_pitch >> 1) >> (texel_pitch >> 2))


def tiled_offset_2d(x: int, y: int, width: int, texel_pitch: int) -> int:
    """XGAddress2DTiledOffset: element index of element (x, y) in a tiled surface whose width
    is `width` elements (blocks for DXT). texel_pitch = bytes per element (1, 2, 4, 8, 16)."""
    aligned_width = (width + 31) & ~31
    log_bpp = _log2_bpp(texel_pitch)
    macro = ((x >> 5) + (y >> 5) * (aligned_width >> 5)) << (log_bpp + 7)
    micro = ((x & 7) + ((y & 6) << 2)) << log_bpp
    offset = macro + ((micro & ~15) << 1) + (micro & 15) + ((y & 8) << (3 + log_bpp)) + ((y & 1) << 4)
    return ((((offset & ~511) << 3) + ((offset & 448) << 2) + (offset & 63)
             + ((y & 16) << 7) + (((((y & 8) >> 2) + (x >> 3)) & 3) << 6)) >> log_bpp)


def tiled_offset_2d_xenia(x: int, y: int, pitch: int, log_bpp: int) -> int:
    """Same function in Xenia's two-part form (texture_address.h: TiledOffset2DOuter + Inner),
    returning a *byte* offset. pitch = width in elements aligned to 32. Kept as an independent
    formulation to cross-check tiled_offset_2d."""
    # outer (row-dependent part)
    macro = ((y >> 5) * (pitch >> 5)) << (log_bpp + 7)
    micro = ((y & 6) << 2) << log_bpp
    outer = macro + ((micro & ~0xF) << 1) + (micro & 0xF) + ((y & 8) << (3 + log_bpp)) + ((y & 1) << 4)
    # inner (column-dependent part)
    macro = (x >> 5) << (log_bpp + 7)
    micro = (x & 7) << log_bpp
    offset = outer + (macro + ((micro & ~0xF) << 1) + (micro & 0xF))
    return (((offset & ~0x1FF) << 3) + ((offset & 0x1C0) << 2) + (offset & 0x3F)
            + ((y & 16) << 7) + (((((y & 8) >> 2) + (x >> 3)) & 3) << 6))


def tiled_size(width: int, height: int, texel_pitch: int) -> int:
    """Bytes occupied by a tiled surface of width x height elements (both padded to 32)."""
    return ((width + 31) & ~31) * ((height + 31) & ~31) * texel_pitch


def untile(data: bytes, width: int, height: int, texel_pitch: int) -> bytes:
    """Tiled -> linear. width/height in elements (blocks for DXT). Output is width*height*pitch."""
    out = bytearray(width * height * texel_pitch)
    p = texel_pitch
    for y in range(height):
        row = y * width
        for x in range(width):
            src = tiled_offset_2d(x, y, width, p) * p
            dst = (row + x) * p
            out[dst:dst + p] = data[src:src + p]
    return bytes(out)


def tile(data: bytes, width: int, height: int, texel_pitch: int) -> bytes:
    """Linear -> tiled (inverse of untile), padded to 32x32 elements."""
    out = bytearray(tiled_size(width, height, texel_pitch))
    p = texel_pitch
    for y in range(height):
        row = y * width
        for x in range(width):
            dst = tiled_offset_2d(x, y, width, p) * p
            src = (row + x) * p
            out[dst:dst + p] = data[src:src + p]
    return bytes(out)
