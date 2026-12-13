"""SpriteFont reader (XNA 4.0 SpriteFontReader).

Payload, after the SpriteFontReader type id (same field order on PC and Xbox 360, all
little-endian; only the embedded texture's pixel data is big-endian on the 360):

    object  Texture2D              (type id + Texture2DReader data, see texture.py)
    object  List<Rectangle> glyphs   (type id + u32 count + count * 4 x i32)
    object  List<Rectangle> cropping
    object  List<char> characters    (type id + u32 count + count * UTF-8 char)
    i32     line spacing
    f32     spacing
    object  List<Vector3> kerning    (type id + u32 count + count * 3 x f32)
    bool    has default character, then a UTF-8 char if true
"""
from __future__ import annotations

from dataclasses import dataclass, field

from .xnb import type_reader


@dataclass
class SpriteFont:
    texture: object
    glyphs: list = field(default_factory=list)
    cropping: list = field(default_factory=list)
    characters: list = field(default_factory=list)
    line_spacing: int = 0
    spacing: float = 0.0
    kerning: list = field(default_factory=list)
    default_character: str | None = None

    def to_json(self) -> dict:
        """Same keys and value shapes as the PC oracle's JSON (xnb.js), texture excluded."""
        return {
            "glyphs": self.glyphs,
            "cropping": self.cropping,
            "characterMap": self.characters,
            "verticalLineSpacing": self.line_spacing,
            "horizontalSpacing": self.spacing,
            "kerning": self.kerning,
            "defaultCharacter": self.default_character,
        }


@type_reader("SpriteFontReader")
def read_spritefont(ctx, info) -> SpriteFont:
    r = ctx.r
    tex = ctx.read_object()
    glyphs = ctx.read_object()
    cropping = ctx.read_object()
    chars = ctx.read_object()
    line_spacing = r.i32()
    spacing = r.f32()
    kerning = ctx.read_object()
    default = r.char() if r.bool() else None
    return SpriteFont(tex, glyphs, cropping, chars, line_spacing, spacing, kerning, default)
