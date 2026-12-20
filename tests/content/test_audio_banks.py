"""Audio build (content/audio_banks.py) and the full XACT parse (content/xact.py).

Synthetic tests run anywhere; the game tests need the extracted Content folder (CM360_CONTENT),
the FFmpeg tests an FFmpeg on PATH (or FFMPEG) with the adpcm_ima_wav encoder, and the
converted-bank tests the converter output (CM360_AUDIO_OUT, default
cm360-work/content-out/ps3/sfx).
"""
import array
import math
import os
import shutil
import struct
import subprocess
import unittest

import _paths  # noqa: F401
from _paths import needs_content, CONTENT

from content import xact, audio_banks

FFMPEG = os.environ.get("FFMPEG") or shutil.which("ffmpeg")
AUDIO_OUT = os.environ.get("CM360_AUDIO_OUT", os.path.expanduser(r"~\Documents\cm360-work\content-out\ps3\sfx"))
BANKS = ("fx", "music", "track", "vox")


class Synthetic(unittest.TestCase):
    def test_volbyte(self):
        self.assertAlmostEqual(xact.volbyte_to_cb(180) / 100, 0.0, delta=0.02)
        self.assertAlmostEqual(xact.volbyte_to_cb(255) / 100, 6.0, delta=0.02)
        self.assertAlmostEqual(xact.volbyte_to_cb(90) / 100, -11.94, delta=0.02)
        self.assertEqual(xact.volbyte_to_cb(0), -9600.0)

    def test_riff_xma2(self):
        r = audio_banks.riff_xma2(b"\0" * 4096, 2, 44100, 8192)
        w = audio_banks.parse_wav(r)
        self.assertEqual((w["tag"], w["channels"], w["rate"], len(w["data"])), (0x166, 2, 44100, 4096))
        fmt = r[20:20 + 52]
        streams, mask, encoded, bpb = struct.unpack_from("<HIII", fmt, 18)
        self.assertEqual((streams, mask, encoded, bpb), (1, 3, 8192, 0x10000))
        self.assertEqual(struct.unpack_from("<H", fmt, 50)[0], 1)   # BlockCount

    def test_ima_block_layout(self):
        # one stereo block: headers (100, idx 0) and (-100, idx 0), then 8 samples per channel
        blk = struct.pack("<hBBhBB", 100, 0, 0, -100, 0, 0) + bytes([0x77] * 4) + bytes([0xFF] * 4)
        s = audio_banks.decode_ima_block(blk, 2)
        self.assertEqual(len(s), 2 * 9)
        self.assertEqual(s[:2], [100, -100])
        self.assertGreater(s[2], 100)       # nibble 7: up
        self.assertLess(s[3], -100)         # nibble 15: down


@unittest.skipUnless(FFMPEG, "FFmpeg not found")
class FfmpegIma(unittest.TestCase):
    def test_reference_decoder_matches_ffmpeg(self):
        rate, n = 44100, 20000
        pcm = array.array("h", [int(12000 * math.sin(i * 0.05) + 3000 * math.sin(i * 0.31)) for i in range(n) for _ in (0, 1)])
        enc = subprocess.run([FFMPEG, "-hide_banner", "-loglevel", "error", "-f", "s16le", "-ar", str(rate), "-ac", "2",
                              "-i", "pipe:0", "-c:a", "adpcm_ima_wav", "-block_size", "1024", "-f", "wav", "pipe:1"],
                             input=pcm.tobytes(), capture_output=True, check=True).stdout
        dec = subprocess.run([FFMPEG, "-hide_banner", "-loglevel", "error", "-f", "wav", "-i", "pipe:0", "-f", "s16le",
                              "pipe:1"], input=enc, capture_output=True, check=True).stdout
        ref = array.array("h")
        ref.frombytes(dec)
        w = audio_banks.parse_wav(enc)
        al = w["block_align"]
        shift, mult = [], []
        for b in range(len(w["data"]) // al):
            blk = w["data"][b * al:(b + 1) * al]
            shift += audio_banks.decode_ima_block(blk, 2, mult=False)
            mult += audio_banks.decode_ima_block(blk, 2, mult=True)
        self.assertEqual(shift[:len(ref)], list(ref[:len(shift)]))     # block layout and nibble order

        def snr(a):
            m = min(len(a), len(pcm))
            e = sum((x - y) ** 2 for x, y in zip(a[:m], pcm[:m]))
            s = sum(x * x for x in pcm[:m])
            return 10 * math.log10(s / max(e, 1))
        self.assertGreaterEqual(snr(mult), snr(shift) - 0.1)            # the runtime's form is not worse


@needs_content
class GameProject(unittest.TestCase):
    def test_global_settings(self):
        with open(os.path.join(CONTENT, "sfx", "sfxproj4.xgs"), "rb") as f:
            gs = xact.read_global_settings(f.read())
        names = [c.name for c in gs.categories]
        for n in ("Global", "Default", "Music", "Freak", "FallBaby", "Chant", "track_vox", "track_git",
                  "track_bass", "track_drums", "track_tambo", "track_crowd"):
            self.assertIn(n, names)
        self.assertTrue(all(c.parent == 0 for c in gs.categories[1:]))
        var = {v.name: v for v in gs.variables}
        self.assertTrue(var["Filter"].is_global and var["AuxFilter"].is_global)
        self.assertEqual([(gs.variables[r.variable].name, r.parameter) for r in gs.rpc_curves],
                         [("Filter", xact.RPC_FILTER_FREQ), ("AuxFilter", xact.RPC_FILTER_FREQ)])

    def test_soundbanks_full(self):
        gs = xact.read_global_settings(open(os.path.join(CONTENT, "sfx", "sfxproj4.xgs"), "rb").read())
        curves = {c.offset for c in gs.rpc_curves}
        for bank in BANKS:
            with self.subTest(bank=bank):
                sb = xact.read_soundbank_full(open(os.path.join(CONTENT, "sfx", bank + ".xsb"), "rb").read())
                self.assertEqual(xact.check_soundbank_layout(sb), [])
                n_waves = len(xact.read_wavebank_header(os.path.join(CONTENT, "sfx", bank + ".xwb")).entries)
                for s in sb.sounds:
                    self.assertTrue(set(s.rpc) <= curves)
                    self.assertLess(s.category, len(gs.categories))
                    for t in s.tracks:
                        for e in t.events:
                            self.assertIn(e.type, xact.PLAY_EVENTS)
                            for w in e.waves:
                                self.assertEqual(w.bank, 0)
                                self.assertLess(w.index, n_waves)
                for c in sb.cues:
                    self.assertTrue((c.sound is None) != (c.variation is None))
                    if c.variation:
                        self.assertTrue(c.variation.entries)


@unittest.skipUnless(os.path.isfile(os.path.join(AUDIO_OUT, "fx.cmwb")), "converted audio banks not found")
class ConvertedBanks(unittest.TestCase):
    def test_wavebanks(self):
        for bank in BANKS:
            with self.subTest(bank=bank), open(os.path.join(AUDIO_OUT, bank + ".cmwb"), "rb") as f:
                head = f.read(64)
                self.assertEqual(head[:4], b"CMWB")
                ver, flags, n, data_off = struct.unpack_from(">IIII", head, 4)
                self.assertEqual(ver, 1)
                self.assertEqual(bool(flags & 1), bank in ("music", "track"))
                table = f.read(32 * n)
                size = os.path.getsize(f.name)
                for i in range(n):
                    codec, ch, align, rate, frames, fpb, off, ln = struct.unpack_from(">BBHIIIII", table, 32 * i)
                    self.assertIn(codec, (1, 2))
                    self.assertIn(ch, (1, 2))
                    self.assertLessEqual(fpb, 4096)
                    self.assertLessEqual(align, 4096)
                    self.assertGreaterEqual(ln, (frames + fpb - 1) // fpb * align)
                    self.assertLessEqual(data_off + off + ln, size)

    def test_soundbanks(self):
        for bank in BANKS:
            with self.subTest(bank=bank), open(os.path.join(AUDIO_OUT, bank + ".cmsb"), "rb") as f:
                d = f.read()
                self.assertEqual(d[:4], b"CMSB")
                (ver, nwb, ncue, nsnd, ntrk, nev, nwave, nvent, nrpc, strsize, name_off,
                 _r) = struct.unpack_from(">12I", d, 4)
                need = 52 + nwb * 4 + ncue * 24 + nvent * 12 + nsnd * 20 + ntrk * 20 + nev * 44 + nwave * 4 + nrpc * 2 + strsize
                self.assertEqual(need, len(d))
                self.assertEqual(d[need - strsize + name_off:].split(b"\0", 1)[0].decode(), bank)


if __name__ == "__main__":
    unittest.main()
