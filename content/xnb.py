"""XNB container reader (XNA Framework 4.0), with the Xbox 360 ('x') rules.

Layout (all multi-byte header fields little-endian, on every platform):

    0   char[3]  "XNB"
    3   char     target platform: 'w' Windows, 'x' Xbox 360, 'm' Windows Phone
    4   u8       format version (5 = XNA 4.0)
    5   u8       flags: 0x01 HiDef profile, 0x80 LZX compressed (XMemCompress)
    6   u32 LE   total file size
    10  u32 LE   decompressed payload size        (only when flags & 0x80)
    10/14        payload (LZX chunks when compressed, see lzx.py)

Payload ("primary" stream), read with XNA's ContentReader, a BinaryReader:

    7-bit int    number of type readers
    per reader:  string (7-bit length + UTF-8) assembly-qualified type name, i32 LE version
    7-bit int    number of shared resources
    object       the primary asset: 7-bit type id (0 = null, else 1-based reader index) + data
    object * n   shared resources

Endianness on the Xbox 360 target (verified on all 502 files of this game): the XNB header,
the type-reader table, 7-bit ints, strings and every primitive written by the standard type
writers (ints, floats, Rectangle, Vector3, char ...) are **little-endian**, exactly like the PC
build -- .NET's BinaryReader is little-endian on the Xbox 360 too. Only opaque GPU/native blobs
are big-endian: Texture2D pixel data (8-in-16 / 8-in-32 swapped and Xenos-tiled, see
texture.py) and the Effect bytecode (a big-endian D3D effect with Xenos microcode, see effect.py).
"""
from __future__ import annotations

import os
import struct
from dataclasses import dataclass, field

from . import lzx

FLAG_HIDEF = 0x01
FLAG_LZX = 0x80
FLAG_LZ4 = 0x40  # MonoGame only; never written by XNA

PLATFORMS = {"w": "Windows", "x": "Xbox 360", "m": "Windows Phone"}


class XnbError(Exception):
    pass


class BinReader:
    """Minimal little-endian BinaryReader (System.IO.BinaryReader semantics)."""

    def __init__(self, data: bytes, pos: int = 0):
        self.data = data
        self.pos = pos

    def remaining(self) -> int:
        return len(self.data) - self.pos

    def _unpack(self, fmt, n):
        if self.pos + n > len(self.data):
            raise XnbError(f"read of {n} bytes past the end at {self.pos}")
        v = struct.unpack_from(fmt, self.data, self.pos)[0]
        self.pos += n
        return v

    def u8(self):
        return self._unpack("<B", 1)

    def bool(self):
        return self._unpack("<B", 1) != 0

    def i16(self):
        return self._unpack("<h", 2)

    def u16(self):
        return self._unpack("<H", 2)

    def i32(self):
        return self._unpack("<i", 4)

    def u32(self):
        return self._unpack("<I", 4)

    def i64(self):
        return self._unpack("<q", 8)

    def f32(self):
        return self._unpack("<f", 4)

    def f64(self):
        return self._unpack("<d", 8)

    def bytes(self, n: int) -> bytes:
        if n < 0 or self.pos + n > len(self.data):
            raise XnbError(f"read of {n} bytes past the end at {self.pos}")
        b = self.data[self.pos:self.pos + n]
        self.pos += n
        return b

    def int7(self) -> int:
        """7-bit encoded int (BinaryReader.Read7BitEncodedInt)."""
        result = shift = 0
        while True:
            b = self.u8()
            result |= (b & 0x7F) << shift
            if not b & 0x80:
                return result
            shift += 7
            if shift > 35:
                raise XnbError("bad 7-bit encoded int")

    def string(self) -> str:
        return self.bytes(self.int7()).decode("utf-8")

    def char(self) -> str:
        """BinaryReader.ReadChar with the default UTF-8 encoding (1-4 bytes)."""
        b0 = self.data[self.pos]
        n = 1 if b0 < 0x80 else 2 if b0 < 0xE0 else 3 if b0 < 0xF0 else 4
        return self.bytes(n).decode("utf-8")


@dataclass
class TypeReaderInfo:
    name: str          # assembly-qualified type name as stored
    version: int

    @property
    def short(self) -> str:
        """Type name without assembly qualification, generic args kept: e.g.
        'Microsoft.Xna.Framework.Content.ListReader`1[[System.Char]]'."""
        return short_type_name(self.name)

    @property
    def base(self) -> str:
        """Last component of the reader class, without namespace or generic args."""
        s = self.short
        s = s.split("[", 1)[0]
        return s.rsplit(".", 1)[-1]


def short_type_name(name: str) -> str:
    """Strip ', Assembly, Version=..., Culture=..., PublicKeyToken=...' from a type name,
    including inside generic argument lists."""
    out = []
    depth = 0
    i = 0
    skip = False
    while i < len(name):
        c = name[i]
        if c == "[":
            depth += 1
            skip = False
            out.append(c)
        elif c == "]":
            depth -= 1
            skip = False
            out.append(c)
        elif c == "," and not skip:
            # a comma directly inside [[...]] or at top level starts an assembly qualification,
            # unless it separates generic arguments ("],[")
            if i + 1 < len(name) and name[i + 1] == "[":
                out.append(c)
            else:
                skip = True
        elif not skip:
            out.append(c)
        i += 1
    return "".join(out)


@dataclass
class XnbFile:
    path: str
    platform: str
    version: int
    flags: int
    file_size: int
    compressed_size: int
    payload: bytes
    readers: list = field(default_factory=list)
    shared_count: int = 0
    primary_pos: int = 0  # offset in payload of the primary object's type id

    @property
    def hidef(self) -> bool:
        return bool(self.flags & FLAG_HIDEF)

    @property
    def compressed(self) -> bool:
        return bool(self.flags & FLAG_LZX)

    def reader(self) -> BinReader:
        return BinReader(self.payload, self.primary_pos)

    @property
    def primary_type(self) -> str:
        """Reader base name of the primary object, e.g. 'Texture2DReader'."""
        r = BinReader(self.payload, self.primary_pos)
        tid = r.int7()
        if tid == 0:
            return "null"
        return self.readers[tid - 1].base


def parse_header(data: bytes):
    if len(data) < 10 or data[:3] != b"XNB":
        raise XnbError("not an XNB file")
    platform = chr(data[3])
    version = data[4]
    flags = data[5]
    file_size = struct.unpack_from("<I", data, 6)[0]
    if flags & FLAG_LZX:
        dsize = struct.unpack_from("<I", data, 10)[0]
        start = 14
    else:
        dsize = file_size - 10
        start = 10
    return platform, version, flags, file_size, dsize, start


def read_xnb(path_or_bytes, name: str | None = None) -> XnbFile:
    if isinstance(path_or_bytes, (bytes, bytearray)):
        data = bytes(path_or_bytes)
        path = name or "<bytes>"
    else:
        path = os.fspath(path_or_bytes)
        with open(path, "rb") as f:
            data = f.read()
    platform, version, flags, file_size, dsize, start = parse_header(data)
    if file_size != len(data):
        raise XnbError(f"{path}: header size {file_size} != file size {len(data)}")
    if version != 5:
        raise XnbError(f"{path}: XNB format version {version}, only 5 (XNA 4.0) is supported")
    if flags & FLAG_LZ4:
        raise XnbError(f"{path}: LZ4 (MonoGame) compression is not supported")
    if flags & FLAG_LZX:
        payload = lzx.decompress_xnb(data[start:], dsize)
    else:
        payload = data[start:]
    x = XnbFile(path, platform, version, flags, file_size, len(data) - start, payload)
    r = BinReader(payload)
    n = r.int7()
    for _ in range(n):
        x.readers.append(TypeReaderInfo(r.string(), r.i32()))
    x.shared_count = r.int7()
    x.primary_pos = r.pos
    return x


# ---------------------------------------------------------------------------------------------
# Object reading (ContentReader.ReadObject) with a registry of type readers.
# ---------------------------------------------------------------------------------------------

READERS = {}          # reader base name -> function(ctx, reader_info) -> value
VALUE_TYPES = {}      # reader base name -> function(ctx) for value types read without a type id


def type_reader(name):
    def deco(fn):
        READERS[name] = fn
        return fn
    return deco


class ContentContext:
    """State for reading one XNB's objects (ContentReader)."""

    def __init__(self, xnb: XnbFile):
        self.xnb = xnb
        self.r = xnb.reader()

    def read_object(self):
        tid = self.r.int7()
        if tid == 0:
            return None
        if tid > len(self.xnb.readers):
            raise XnbError(f"type id {tid} out of range ({len(self.xnb.readers)} readers)")
        info = self.xnb.readers[tid - 1]
        return self.read_with(info)

    def read_with(self, info: TypeReaderInfo):
        fn = READERS.get(info.base)
        if fn is None:
            raise XnbError(f"no reader for {info.short}")
        return fn(self, info)

    def read_raw_value(self, element_short: str):
        """Read a value-type element (no type id) given its CLR type name."""
        base = element_short.rsplit(".", 1)[-1]
        fn = VALUE_TYPES.get(base)
        if fn is None:
            raise XnbError(f"no value reader for {element_short}")
        return fn(self)

    def read_primary(self):
        self.r.pos = self.xnb.primary_pos
        obj = self.read_object()
        shared = [self.read_object() for _ in range(self.xnb.shared_count)]
        return obj, shared


def _generic_arg(short: str) -> str:
    # 'X.ListReader`1[[System.Char]]' -> 'System.Char'
    a = short.find("[[")
    return short[a + 2:short.rfind("]]")] if a >= 0 else ""


# value types ---------------------------------------------------------------------------------

def _rect(ctx):
    r = ctx.r
    return {"x": r.i32(), "y": r.i32(), "width": r.i32(), "height": r.i32()}


def _vec3(ctx):
    r = ctx.r
    return {"x": r.f32(), "y": r.f32(), "z": r.f32()}


def _vec2(ctx):
    r = ctx.r
    return {"x": r.f32(), "y": r.f32()}


VALUE_TYPES.update({
    "Rectangle": _rect,
    "Vector3": _vec3,
    "Vector2": _vec2,
    "Char": lambda ctx: ctx.r.char(),
    "Int32": lambda ctx: ctx.r.i32(),
    "Single": lambda ctx: ctx.r.f32(),
    "Boolean": lambda ctx: ctx.r.bool(),
})


@type_reader("RectangleReader")
def _rd_rect(ctx, info):
    return _rect(ctx)


@type_reader("Vector3Reader")
def _rd_vec3(ctx, info):
    return _vec3(ctx)


@type_reader("CharReader")
def _rd_char(ctx, info):
    return ctx.r.char()


@type_reader("Int32Reader")
def _rd_i32(ctx, info):
    return ctx.r.i32()


@type_reader("StringReader")
def _rd_str(ctx, info):
    return ctx.r.string()


@type_reader("ListReader`1")
def _rd_list(ctx, info):
    elem = _generic_arg(info.short)
    n = ctx.r.u32()
    base = elem.rsplit(".", 1)[-1]
    if base in VALUE_TYPES:
        return [ctx.read_raw_value(elem) for _ in range(n)]
    return [ctx.read_object() for _ in range(n)]

# Texture2DReader, SpriteFontReader and EffectReader are registered by texture.py,
# spritefont.py and effect.py.
