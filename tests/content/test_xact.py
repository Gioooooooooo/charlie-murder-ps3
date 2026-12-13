import csv
import os
import struct
import unittest

import _paths  # noqa: F401
from _paths import needs_content, CONTENT, ORACLE

from content import xact


class Synthetic(unittest.TestCase):
    def test_miniwaveformat(self):
        raw = 1 | (2 << 2) | (44100 << 5) | (4 << 23) | (1 << 31)
        f = xact.MiniWaveFormat(raw)
        self.assertEqual((f.codec, f.channels, f.rate, f.block_align_field), ("XMA", 2, 44100, 4))
        adpcm = xact.MiniWaveFormat(2 | (1 << 2) | (22050 << 5) | ((512 - 22) << 23 & 0x7F800000))
        self.assertEqual(adpcm.codec, "ADPCM")

    def _bank(self, e):
        segs = [(52, 96), (148, 24), (0, 0), (0, 0), (2048, 100)]
        head = b"WBND" if e == "<" else b"DNBW"
        head += struct.pack(e + "II", 46, 44) + b"".join(struct.pack(e + "II", *s) for s in segs)
        bank = struct.pack(e + "II", 0, 1) + b"test".ljust(64, b"\0") + struct.pack(e + "IIIIQ", 24, 64, 2048, 0, 0)
        fmt = 0 | (1 << 2) | (22050 << 5) | (1 << 31)
        entry = struct.pack(e + "6I", 1000 << 4, fmt, 0, 100, 0, 0)
        return head + bank + entry

    def test_wavebank_both_byte_orders(self):
        for e in "<>":
            wb = xact.read_wavebank(self._bank(e))
            self.assertEqual(wb.big_endian, e == ">")
            self.assertEqual(wb.name, "test")
            en, = wb.entries
            self.assertEqual((en.duration, en.format.codec, en.format.rate, en.offset, en.length),
                             (1000, "PCM", 22050, 2048, 100))


@needs_content
class GameBanks(unittest.TestCase):
    EXPECT = {"fx": (187, 170), "music": (48, 48), "track": (18, 18), "vox": (402, 264)}

    def test_banks(self):
        sfx = os.path.join(CONTENT, "sfx")
        for bank, (n_waves, n_cues) in self.EXPECT.items():
            with self.subTest(bank=bank):
                p = os.path.join(sfx, bank + ".xwb")
                wb = xact.read_wavebank_header(p)
                self.assertTrue(wb.big_endian)
                self.assertEqual(len(wb.entries), n_waves)
                # the last entry's data ends exactly at the end of the file
                self.assertEqual(max(e.offset + e.length for e in wb.entries), os.path.getsize(p))
                self.assertEqual({e.format.codec for e in wb.entries}, {"XMA"})
                self.assertTrue(all(e.format.channels in (1, 2) for e in wb.entries))
                with open(os.path.join(sfx, bank + ".xsb"), "rb") as f:
                    sb = xact.read_soundbank(f.read())
                self.assertEqual(sb.wave_banks, [bank])
                self.assertEqual(len(sb.cues), n_cues)
                for c in sb.cues:
                    if c.sound and not c.sound["complex"]:
                        self.assertLess(c.sound["track"], n_waves)

    def test_cue_names_against_pc_candidates(self):
        # reports/audio_cue_candidates.csv: names scraped from the PC build's .xsb files
        csvp = os.path.join(os.path.dirname(os.path.dirname(ORACLE)), "reports", "audio_cue_candidates.csv")
        if not os.path.exists(csvp):
            self.skipTest("PC cue candidate list not found")
        pc = {}
        with open(csvp, encoding="utf-8") as f:
            for row in csv.DictReader(f):
                pc.setdefault(row["bank"], set()).add(row["cue"])
        for bank in self.EXPECT:
            with open(os.path.join(CONTENT, "sfx", bank + ".xsb"), "rb") as f:
                sb = xact.read_soundbank(f.read())
            names = {c.name for c in sb.cues}
            with self.subTest(bank=bank):
                self.assertEqual(names - pc.get(bank, set()), set())


if __name__ == "__main__":
    unittest.main()
