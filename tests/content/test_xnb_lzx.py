import struct
import unittest

import _paths  # noqa: F401  (sets sys.path)
from _paths import needs_content, needs_full, content_path, all_xnb

from content import xnb, lzx
import content


class _BitWriter:
    """LZX bit order: 16-bit little-endian words, filled MSB first."""

    def __init__(self):
        self.words = []
        self.cur = 0
        self.n = 0

    def put(self, value, bits):
        for i in reversed(range(bits)):
            self.cur = (self.cur << 1) | ((value >> i) & 1)
            self.n += 1
            if self.n == 16:
                self.words.append(self.cur)
                self.cur = self.n = 0

    def align(self):
        if self.n:
            self.put(0, 16 - self.n)
        else:
            self.put(0, 16)   # LZX drops 1..16 bits, never 0

    def bytes(self):
        return struct.pack("<%dH" % len(self.words), *self.words)


def uncompressed_lzx_xnb_payload(raw: bytes) -> bytes:
    """An XNB LZX stream holding `raw` in one uncompressed (type 3) block."""
    bw = _BitWriter()
    bw.put(0, 1)               # no Intel E8 translation header
    bw.put(3, 3)               # block type: uncompressed
    bw.put(len(raw) >> 8, 16)  # block size, 24 bits
    bw.put(len(raw) & 0xFF, 8)
    bw.align()
    body = bw.bytes() + struct.pack("<III", 1, 1, 1) + raw
    if len(raw) & 1:
        body += b"\0"
    n = len(raw)
    return bytes((0xFF, n >> 8, n & 0xFF, len(body) >> 8, len(body) & 0xFF)) + body


class SyntheticLzx(unittest.TestCase):
    def test_uncompressed_block(self):
        raw = bytes(range(256)) * 3 + b"xyz"
        out = lzx.decompress_xnb(uncompressed_lzx_xnb_payload(raw), len(raw))
        self.assertEqual(out, raw)

    def test_xnb_header_and_reader_table(self):
        # a tiny uncompressed Xbox 360 XNB holding an Int32 via Int32Reader
        name = b"Microsoft.Xna.Framework.Content.Int32Reader"
        payload = bytes([1, len(name)]) + name + struct.pack("<i", 0) + bytes([0, 1]) + struct.pack("<i", -7)
        data = b"XNBx\x05\x01" + struct.pack("<I", 10 + len(payload)) + payload
        x = xnb.read_xnb(data)
        self.assertEqual(x.platform, "x")
        self.assertTrue(x.hidef)
        self.assertEqual(x.readers[0].base, "Int32Reader")
        ctx = xnb.ContentContext(x)
        obj, shared = ctx.read_primary()
        self.assertEqual(obj, -7)
        self.assertEqual(ctx.r.pos, len(x.payload))

    def test_lzx_compressed_xnb_container(self):
        name = b"Microsoft.Xna.Framework.Content.StringReader"
        payload = bytes([1, len(name)]) + name + struct.pack("<i", 0) + bytes([0, 1, 5]) + b"hello"
        comp = uncompressed_lzx_xnb_payload(payload)
        data = b"XNBx\x05\x81" + struct.pack("<II", 14 + len(comp), len(payload)) + comp
        x = xnb.read_xnb(data)
        self.assertTrue(x.compressed)
        self.assertEqual(xnb.ContentContext(x).read_primary()[0], "hello")

    def test_short_type_name(self):
        s = ("Microsoft.Xna.Framework.Content.ListReader`1[[Microsoft.Xna.Framework.Rectangle, "
             "Microsoft.Xna.Framework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553]]")
        self.assertEqual(xnb.short_type_name(s),
                         "Microsoft.Xna.Framework.Content.ListReader`1[[Microsoft.Xna.Framework.Rectangle]]")


@needs_content
class GameXnb(unittest.TestCase):
    SAMPLE = ["fx/tint.xnb", "fonts/Arial.xnb", "gfx/1x1.xnb", "gfx/icons.xnb", "gfx/scenes/tommy.xnb"]

    def test_sample_files_read_completely(self):
        for rel in self.SAMPLE:
            with self.subTest(rel=rel):
                x = xnb.read_xnb(content_path(*rel.split("/")))
                self.assertEqual(x.platform, "x")
                ctx = xnb.ContentContext(x)
                ctx.read_primary()
                self.assertEqual(ctx.r.pos, len(x.payload), "reader must consume the whole payload")

    @needs_full
    def test_every_xnb(self):
        files = all_xnb()
        self.assertEqual(len(files), 502)
        for p, rel in files:
            with self.subTest(rel=rel):
                x, obj, shared = content.load_xnb(p)
                self.assertIsNotNone(obj)


if __name__ == "__main__":
    unittest.main()
