import os
import struct
import unittest

import _paths  # noqa: F401
from _paths import needs_content, content_path, CONTENT

import content
from content import effect, ucode


def cf_slot(a, b):
    """Pack two 48-bit CF instructions given as (lo32, hi16)."""
    return (a[0], a[1] | ((b[0] & 0xFFFF) << 16), (b[0] >> 16) | (b[1] << 16))


def alu(vop, vdest, vmask, src1, src2, src3=(0, 0, 0), sop=ucode.SCALAR_RETAIN_PREV, smask=0,
        export=False, sdest=0):
    """src = (reg, sel(1 = temp), swizzle byte)."""
    w0 = vdest | (sdest << 8) | (int(export) << 15) | (vmask << 16) | (smask << 20) | (sop << 26)
    w1 = (src1[2] << 16) | (src2[2] << 8) | src3[2]
    w2 = (src1[0] << 16) | (src2[0] << 8) | src3[0] | (vop << 24) | (src1[1] << 31) | (src2[1] << 30) | (src3[1] << 29)
    return (w0, w1, w2)


XXXX = 0x6C   # relative encoding of .xxxx
WWWW = 0x1B   # relative encoding of .wwww


class Microcode(unittest.TestCase):
    def _program(self):
        exec_fetch = (2 | (1 << 12) | (1 << 16), 1 << 12)        # exec addr=2 cnt=1, slot 0 = fetch
        alloc_colors = (0, (12 << 12) | (2 << 9))
        exece = (3 | (2 << 12), 2 << 12)                          # exece addr=3 cnt=2, all ALU
        nop = (0, 0)
        tfetch = (1 | (1 << 19) | (0b000100 << 26),
                  0x688 | (3 << 12) | (3 << 14) | (3 << 16) | (7 << 18) | (7 << 21),
                  1 << 14)
        add_x = alu(0, 0, 0b0001, (0, 1, XXXX), (0, 0, XXXX), export=True)
        # mad oC0.xyz with scalar maxs writing w, and both masks on w -> constant 1.0 there
        mad = alu(11, 0, 0b1110, (0, 1, 0), (1, 0, XXXX), (2, 0, WWWW), sop=5, smask=0b1001, export=True)
        words = cf_slot(exec_fetch, alloc_colors) + cf_slot(exece, nop) + tfetch + add_x + mad
        return words

    def test_disassemble_constructed_program(self):
        d = ucode.disassemble(self._program(), "ps")
        self.assertEqual([c.name for c in d.cf], ["exec", "alloc", "exece"])
        self.assertEqual(d.fetch_count, 1)
        self.assertEqual(d.alu_count, 2)
        text = "\n".join(d.lines)
        self.assertIn("tfetch2D r0.xyzw, r0.xy, tf0", text)
        self.assertIn("alloc colors", text)
        self.assertIn("add oC0.x___, r0.x, c0.x", text)
        self.assertIn("mad oC0._yz_, r0, c1.x, c2.w", text)
        self.assertIn("; oC0.___w = 1.0", text)
        self.assertIn("maxs oC0.x___, c2.w", text)
        self.assertEqual(d.consts_used, {0, 1, 2})
        self.assertEqual(d.fetch_consts, {0})
        self.assertEqual(d.unknown, [])

    def test_swizzle_decoding(self):
        self.assertEqual(ucode.alu_swizzle(0), [0, 1, 2, 3])
        self.assertEqual(ucode.alu_swizzle(XXXX), [0, 0, 0, 0])
        self.assertEqual(ucode.alu_swizzle(WWWW), [3, 3, 3, 3])

    def test_cf_split(self):
        a, b = ucode.split_cf_slot(0x11112222, 0x3333AAAA, 0x44445555)
        self.assertEqual(a, (0x11112222, 0xAAAA))
        self.assertEqual(b, (0x55553333, 0x4444))


@needs_content
class GameEffects(unittest.TestCase):
    def _effects(self):
        d = os.path.join(CONTENT, "fx")
        for f in sorted(os.listdir(d)):
            if f.endswith(".xnb"):
                yield f, content.load_xnb(os.path.join(d, f))[1]

    def test_all_effects_parse_and_disassemble(self):
        n = 0
        for f, e in self._effects():
            with self.subTest(f=f):
                self.assertIsInstance(e, effect.Effect)
                self.assertTrue(e.big_endian)
                self.assertGreaterEqual(len(e.techniques), 1)
                blobs = list(e.shader_blobs())
                self.assertGreaterEqual(len(blobs), 1)
                for t, p, kind, blob in blobs:
                    sh = effect.parse_shader_container(blob)
                    self.assertEqual(sh.ctab_target, "ps_3_0")
                    d = ucode.disassemble_bytes(sh.microcode, sh.kind)
                    self.assertEqual(d.unknown, [])
                    self.assertTrue(any(c.name.startswith(("exece", "cexece")) for c in d.cf))
                    # every float constant read is a CTAB constant or a literal register
                    ctab = set()
                    for c in sh.constants:
                        if c.register_set == 2:
                            ctab.update(range(c.register_index, c.register_index + c.register_count))
                    lits = set(sh.literal_registers())
                    self.assertTrue(d.consts_used <= ctab | lits, (f, d.consts_used - ctab - lits))
                    # the literal image agrees with the definition table where there is one
                    rng = sh.float_literal_range()
                    if rng:
                        self.assertEqual(rng[0] - 256, sh.literal_base)
                        self.assertEqual(rng[1] * 4, len(sh.literal_data))
                    n += 1
        self.assertEqual(n, 15)

    def test_tint_constants(self):
        _, e, _ = content.load_xnb(content_path("fx", "tint.xnb"))
        self.assertEqual([p.name for p in e.parameters], ["samplerState", "r", "g", "b"])
        (t, p, kind, blob), = e.shader_blobs()
        self.assertEqual((t.name, p.name, kind), ("TintTechnique", "P0", "ps"))
        sh = effect.parse_shader_container(blob)
        self.assertEqual(sorted(c.describe() for c in sh.constants),
                         ["b: c2", "g: c1", "r: c0", "samplerState: s0"])


if __name__ == "__main__":
    unittest.main()
