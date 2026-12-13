import os
import struct
import unittest

import _paths  # noqa: F401
from _paths import needs_content, needs_oracle, needs_full, content_path, all_xnb, ORACLE

import content
from content import xenos, texture, rsx, oracle


class Swaps(unittest.TestCase):
    def test_swaps(self):
        b = bytes(range(8))
        self.assertEqual(xenos.swap8in16(b), bytes([1, 0, 3, 2, 5, 4, 7, 6]))
        self.assertEqual(xenos.swap8in32(b), bytes([3, 2, 1, 0, 7, 6, 5, 4]))
        self.assertEqual(xenos.swap16in32(b), bytes([2, 3, 0, 1, 6, 7, 4, 5]))
        for f in (xenos.swap8in16, xenos.swap8in32, xenos.swap16in32):
            self.assertEqual(f(f(b)), b)


class Tiling(unittest.TestCase):
    def test_two_formulations_agree(self):
        for pitch in (1, 2, 4, 8, 16):
            log_bpp = {1: 0, 2: 1, 4: 2, 8: 3, 16: 4}[pitch]
            for width in (32, 64, 96, 160):
                aligned = (width + 31) & ~31
                for y in range(0, 70, 3):
                    for x in range(0, width):
                        a = xenos.tiled_offset_2d(x, y, width, pitch) * pitch
                        b = xenos.tiled_offset_2d_xenia(x, y, aligned, log_bpp)
                        self.assertEqual(a, b, (pitch, width, x, y))

    def test_tiled_offsets_are_a_permutation_of_each_tile(self):
        for pitch in (4, 8, 16):
            w = h = 64
            offs = {xenos.tiled_offset_2d(x, y, w, pitch) for y in range(h) for x in range(w)}
            self.assertEqual(offs, set(range(w * h)))

    def test_tile_untile_roundtrip(self):
        w, h, p = 40, 37, 8
        data = bytes((i * 7) & 0xFF for i in range(w * h * p))
        t = xenos.tile(data, w, h, p)
        self.assertEqual(len(t), xenos.tiled_size(w, h, p))
        self.assertEqual(xenos.untile(t, w, h, p), data)

    def test_xbox_to_pc_tiled_path(self):
        # a DXT1 level 64x64 texels = 16x16 blocks, built tiled + 8-in-16 swapped
        lin = bytes((i * 13) & 0xFF for i in range(16 * 16 * 8))
        x360 = xenos.swap8in16(xenos.tile(lin, 16, 16, 8))
        self.assertEqual(texture.xbox_to_pc(4, 64, 64, x360, tiled=True), lin)


class Dxt(unittest.TestCase):
    def test_dxt1_block(self):
        # c0 = pure red 565, c1 = pure blue, indices 0,1,2,3 in the first row
        blk = struct.pack("<HHI", 0xF800, 0x001F, 0b11100100)
        px = texture.decode_block(4, blk)
        self.assertEqual(px[0], bytes((255, 0, 0, 255)))
        self.assertEqual(px[1], bytes((0, 0, 255, 255)))
        self.assertEqual(px[2], bytes((170, 0, 85, 255)))   # floor(255*2/3), floor(255/3)
        self.assertEqual(px[3], bytes((85, 0, 170, 255)))

    def test_dxt1_transparent_mode(self):
        blk = struct.pack("<HHI", 0x001F, 0xF800, 0b11)
        self.assertEqual(texture.decode_block(4, blk)[0], b"\0\0\0\0")

    def test_dxt5_alpha(self):
        blk = bytes([255, 0]) + (1).to_bytes(6, "little") + struct.pack("<HHI", 0xFFFF, 0xFFFF, 0)
        px = texture.decode_block(6, blk)
        self.assertEqual(px[0][3], 0)       # code 1 = a1
        self.assertEqual(px[1][3], 255)     # code 0 = a0


class Rsx(unittest.TestCase):
    def test_swizzle_index_small(self):
        # 4x4: bits interleaved x0 y0 x1 y1
        self.assertEqual([rsx.swizzle_index(x, 0, 4, 4) for x in range(4)], [0, 1, 4, 5])
        self.assertEqual([rsx.swizzle_index(0, y, 4, 4) for y in range(4)], [0, 2, 8, 10])
        # 8x2: one y bit, then the remaining x bits
        self.assertEqual([rsx.swizzle_index(x, 1, 8, 2) for x in range(8)], [2, 3, 6, 7, 10, 11, 14, 15])

    def test_swizzle_permutation_and_roundtrip(self):
        for w, h in ((1, 1), (8, 8), (16, 4), (2, 32)):
            idx = {rsx.swizzle_index(x, y, w, h) for y in range(h) for x in range(w)}
            self.assertEqual(idx, set(range(w * h)))
            data = bytes((i * 5) & 0xFF for i in range(w * h * 4))
            self.assertEqual(rsx.unswizzle(rsx.swizzle(data, w, h, 4), w, h, 4), data)

    def test_color_to_argb(self):
        t = rsx.build(0, 1, 1, [bytes((10, 20, 30, 40))])
        self.assertEqual(t.data, bytes((40, 10, 20, 30)))
        self.assertEqual(t.gcm_format, rsx.GCM_A8R8G8B8)
        self.assertTrue(t.swizzled)

    def test_linear_dxt_with_mips_roundtrip(self):
        levels = [bytes((i + k) & 0xFF for i in range(texture.level_size(6, 64 >> k, 32 >> k)))
                  for k in range(6)]
        t = rsx.build(6, 64, 32, levels)
        self.assertEqual(t.gcm_format, rsx.GCM_DXT45 | rsx.GCM_LN)
        self.assertEqual(t.pitch, 16 * 16)
        back = rsx.to_pc_levels(rsx.parse(t.to_bytes()))
        self.assertEqual(back, levels)

    def test_remap_identity_value(self):
        self.assertEqual(rsx.REMAP_IDENTITY, 0xAAE4)


@needs_content
class GameTextures(unittest.TestCase):
    def test_level_sizes_are_linear(self):
        for rel in ("gfx/scenes/tommy.xnb", "gfx/upsell/upsell1.xnb", "gfx/icons.xnb"):
            with self.subTest(rel=rel):
                _, t, _ = content.load_xnb(content_path(*rel.split("/")))
                for i, lv in enumerate(t.levels):
                    self.assertEqual(len(lv), texture.level_size(t.format, *t.level_dims(i)))

    def test_rsx_roundtrip(self):
        _, t, _ = content.load_xnb(content_path("gfx", "icons.xnb"))
        r = rsx.build(t.format, t.width, t.height, t.pc_levels())
        self.assertTrue(r.swizzled)
        self.assertEqual(rsx.to_pc_levels(rsx.parse(r.to_bytes())), t.pc_levels())


@needs_oracle
class OracleTextures(unittest.TestCase):
    SAMPLE = ["gfx/1x1", "gfx/icons", "gfx/scenes/tommy", "gfx/upsell/upsell1", "fonts/Arial"]

    def _check(self, rel):
        _, obj, _ = content.load_xnb(content_path(*(rel + ".xnb").split("/")))
        tex = getattr(obj, "texture", obj)
        size, theirs = oracle.load_png_rgba(os.path.join(ORACLE, *(rel + ".png").split("/")))
        self.assertEqual(size, tex.level_dims(0))
        return tex, size, theirs

    def test_sample_exact(self):
        for rel in self.SAMPLE:
            with self.subTest(rel=rel):
                tex, size, theirs = self._check(rel)
                self.assertTrue(oracle.compare_rgba(size, oracle.texture_oracle_rgba(tex), theirs)["exact"])

    def test_negative_controls(self):
        # without the endian swap, or read as Xenos-tiled, the 360 data does not match
        tex, size, theirs = self._check("gfx/icons")
        raw = oracle.xnbjs_view(tex.levels[0])
        self.assertFalse(oracle.compare_rgba(size, raw, theirs)["exact"])
        tiled = oracle.xnbjs_view(texture.decode_rgba(0, *size, tex.pc_level(0, tiled=True)))
        self.assertFalse(oracle.compare_rgba(size, tiled, theirs)["exact"])

    @needs_full
    def test_every_texture(self):
        known = {  # not decoder errors, see docs/CONTENT.md
            "SpriteFont1_JPN": "oracle PNG garbled",
            "gfx/attribs": "PC sheet is larger", "gfx/text": "PC sheet is larger",
            "gfx/shipin": "local art difference", "gfx/scenes/standrex": "art difference",
        }
        exact = 0
        for p, rel in all_xnb():
            relne = rel[:-4]
            if not os.path.exists(os.path.join(ORACLE, *(relne + ".png").split("/"))):
                continue
            _, obj, _ = content.load_xnb(p)
            tex = getattr(obj, "texture", obj)
            if not isinstance(tex, texture.Texture2D):
                continue
            size, theirs = oracle.load_png_rgba(os.path.join(ORACLE, *(relne + ".png").split("/")))
            ok = size == tex.level_dims(0) and oracle.compare_rgba(size, oracle.texture_oracle_rgba(tex), theirs)["exact"]
            if relne in known:
                self.assertFalse(ok, f"{relne} now matches: update the known list")
            else:
                self.assertTrue(ok, relne)
                exact += 1
        self.assertEqual(exact, 482)


if __name__ == "__main__":
    unittest.main()
