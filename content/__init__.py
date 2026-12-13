"""Xbox 360 content decoder/converter for the Charlie Murder PS3 port.

Reads the Xbox 360 (platform 'x') XNB files and XACT banks of the XBLA build. No game data
lives in this repository; point the tools at your own extracted package.

    python tools/convert_content.py --help

Modules: xnb (container + type readers), lzx (XMemCompress/LZX), xenos (360 endian swaps and
tiling), texture (Texture2D, DXT decode), rsx (PS3 GCM texture output), spritefont, effect
(D3D9-style effect + Xenos shader container), ucode (Xenos microcode disassembler), xact
(.xwb/.xsb), oracle (comparison with the PC build). Format details: docs/CONTENT.md.
"""
from __future__ import annotations

from . import xnb, texture, spritefont, effect  # noqa: F401  (registers the type readers)

__all__ = ["load_xnb"]


def load_xnb(path):
    """Read an XNB and its primary object. Returns (XnbFile, object, shared_resources)."""
    x = xnb.read_xnb(path)
    ctx = xnb.ContentContext(x)
    obj, shared = ctx.read_primary()
    return x, obj, shared
