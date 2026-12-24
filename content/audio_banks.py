"""Build-time audio: XACT banks (Xbox 360, XMA) -> the runtime files of xna/native/audio.

XMA decoding is done by FFmpeg (its xma2 decoder). Each wave bank entry's XMA packets are
wrapped in a RIFF WAVE whose 'fmt ' chunk is an XMA2WAVEFORMATEX (format tag 0x166), which
FFmpeg's wav demuxer reads; FFmpeg then writes the wave in the runtime codec:

  IMA ADPCM  (default) Microsoft IMA ADPCM blocks (adpcm_ima_wav), 4 bits per sample
  PCM16      16-bit big-endian PCM, 1024-frame blocks

at the wave's own sample rate and channel count. The mixer (xna/native/audio/cmaudio.c)
resamples to 48 kHz.

Runtime files (all integers big-endian, see docs/AUDIO.md for the field tables):

  <bank>.cmwb   wave bank: entry table + wave data (in-memory or streamed by the runtime)
  <bank>.cmsb   sound bank: cues, variation tables, sounds, tracks, play events, waves
  <name>.cmgs   global settings: categories, variables, RPC curves

The game opens Content/sfx/sfxproj4.xgs, fx.xwb, fx.xsb, ...; the runtime loads the file with
the same name and the extension .cmgs / .cmwb / .cmsb.
"""
from __future__ import annotations

import hashlib
import json
import os
import struct
import subprocess
import time
from concurrent.futures import ThreadPoolExecutor

from . import xact

CODEC_NONE, CODEC_PCM16BE, CODEC_IMA = 0, 1, 2
CODEC_NAMES = {"pcm16": CODEC_PCM16BE, "ima": CODEC_IMA}
PCM_BLOCK_FRAMES = 1024
WB_STREAMED = 1

# IMA ADPCM block size (bytes, all channels): 1024 for in-memory banks (2041 mono / 1017 stereo
# frames per block), 2048 for streamed banks (fewer headers, one 2 KB read unit).
IMA_BLOCK_MEMORY = 1024
IMA_BLOCK_STREAM = 2048
STREAM_ALIGN = 2048
MEMORY_ALIGN = 16


class AudioBuildError(Exception):
    pass


# ----------------------------------------------------------------------------- XMA -> RIFF

def riff_xma2(data: bytes, channels: int, rate: int, samples: int, block: int = 0x10000) -> bytes:
    """A RIFF WAVE holding the XMA2 packets of one wave bank entry (XMA2WAVEFORMATEX,
    52-byte 'fmt ' chunk). XACT banks use 64 KB XMA blocks."""
    blocks = max(1, (len(data) + block - 1) // block)
    fmt = struct.pack("<HHIIHHH", 0x166, channels, rate, rate * channels * 2, channels * 2, 16, 34)
    # NumStreams, ChannelMask, SamplesEncoded, BytesPerBlock, PlayBegin, PlayLength,
    # LoopBegin, LoopLength, LoopCount, EncoderVersion, BlockCount
    fmt += struct.pack("<HIIIIIIIBBH", 1, 0x4 if channels == 1 else 0x3, samples, block,
                       0, 0, 0, 0, 0, 4, blocks)
    body = b"WAVE" + b"fmt " + struct.pack("<I", len(fmt)) + fmt + b"data" + struct.pack("<I", len(data)) + data
    return b"RIFF" + struct.pack("<I", len(body)) + body


def parse_wav(buf: bytes) -> dict:
    """Minimal RIFF WAVE reader: format tag, channels, rate, block align, samples per block
    (IMA), 'fact' sample count and the data chunk."""
    if buf[:4] != b"RIFF" or buf[8:12] != b"WAVE":
        raise AudioBuildError("not a RIFF WAVE")
    o = 12
    out = {}
    while o + 8 <= len(buf):
        cid = buf[o:o + 4]
        size, = struct.unpack_from("<I", buf, o + 4)
        body = buf[o + 8:o + 8 + size]
        if cid == b"fmt ":
            tag, ch, rate, _abps, align, bits = struct.unpack_from("<HHIIHH", body, 0)
            out.update(tag=tag, channels=ch, rate=rate, block_align=align, bits=bits)
            if tag == 0x11 and len(body) >= 20:
                out["samples_per_block"], = struct.unpack_from("<H", body, 18)
        elif cid == b"fact":
            out["fact"], = struct.unpack_from("<I", body, 0)
        elif cid == b"data":
            out["data"] = body
        o += 8 + size + (size & 1)
    if "data" not in out:
        raise AudioBuildError("no data chunk")
    return out


IMA_STEPS = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80,
             88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598,
             658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327,
             3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289,
             16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767]
IMA_INDEX = [-1, -1, -1, -1, 2, 4, 6, 8]


def decode_ima_block(blk: bytes, channels: int, mult: bool = True) -> list:
    """Reference decoder of one Microsoft IMA ADPCM block -> interleaved samples.
    mult=True: difference ((2n+1) * step) >> 3, the reconstruction FFmpeg's encoder tracks and
    the runtime uses (xna/native/audio/cmaudio.c); mult=False: the shift-and-add form of the
    IMA reference, which is what FFmpeg's decoder computes (bit-exact)."""
    pred, idx, out = [], [], [[] for _ in range(channels)]
    for c in range(channels):
        p, i = struct.unpack_from("<hB", blk, 4 * c)
        pred.append(p)
        idx.append(min(88, i))
        out[c].append(p)
    o = 4 * channels
    while o + 4 * channels <= len(blk):
        for c in range(channels):
            for byte in blk[o + 4 * c:o + 4 * c + 4]:
                for nib in (byte & 15, byte >> 4):
                    step = IMA_STEPS[idx[c]]
                    if mult:
                        d = ((2 * (nib & 7) + 1) * step) >> 3
                    else:
                        d = step >> 3
                        if nib & 4:
                            d += step
                        if nib & 2:
                            d += step >> 1
                        if nib & 1:
                            d += step >> 2
                    pred[c] = max(-32768, min(32767, pred[c] - d if nib & 8 else pred[c] + d))
                    idx[c] = max(0, min(88, idx[c] + IMA_INDEX[nib & 7]))
                    out[c].append(pred[c])
        o += 4 * channels
    return [out[c][k] for k in range(len(out[0])) for c in range(channels)]


def _ffmpeg_run(ffmpeg, args, inp):
    cp = subprocess.run([ffmpeg, "-hide_banner", "-nostdin", "-loglevel", "error"] + args,
                        input=inp, capture_output=True)
    if cp.returncode != 0:
        raise AudioBuildError(f"ffmpeg failed ({cp.returncode}): {cp.stderr.decode(errors='replace')[:400]}")
    return cp.stdout


def decode_entry(ffmpeg: str, xma: bytes, entry: xact.WaveEntry, codec: int, ima_block: int) -> dict:
    """Decode one XMA entry with FFmpeg into the runtime codec. Returns codec, channels, rate,
    frames, block_align, frames_per_block and the wave data (whole blocks)."""
    ch, rate = entry.format.channels, entry.format.rate
    riff = riff_xma2(xma, ch, rate, entry.duration)
    if codec == CODEC_IMA:
        wav = parse_wav(_ffmpeg_run(ffmpeg, ["-f", "wav", "-i", "pipe:0", "-c:a", "adpcm_ima_wav",
                                             "-block_size", str(ima_block), "-f", "wav", "pipe:1"], riff))
        if wav.get("tag") != 0x11 or wav["channels"] != ch:
            raise AudioBuildError(f"unexpected FFmpeg output format {wav.get('tag')}/{wav.get('channels')}")
        align = wav["block_align"]
        fpb = wav.get("samples_per_block") or (1 + (align // ch - 4) * 2)
        frames = wav.get("fact")
        data = wav["data"]
        if frames is None:  # no fact chunk: count whole blocks
            frames = len(data) // align * fpb
        nblocks = (frames + fpb - 1) // fpb
        data = data[:nblocks * align]
        if len(data) < nblocks * align:
            raise AudioBuildError("IMA data shorter than its sample count")
        return {"codec": CODEC_IMA, "channels": ch, "rate": rate, "frames": frames,
                "block_align": align, "frames_per_block": fpb, "data": data}
    pcm = _ffmpeg_run(ffmpeg, ["-f", "wav", "-i", "pipe:0", "-f", "s16be", "-acodec", "pcm_s16be", "pipe:1"], riff)
    frames = len(pcm) // (2 * ch)
    align = PCM_BLOCK_FRAMES * 2 * ch
    nblocks = (frames + PCM_BLOCK_FRAMES - 1) // PCM_BLOCK_FRAMES
    data = pcm[:frames * 2 * ch].ljust(nblocks * align, b"\0")
    return {"codec": CODEC_PCM16BE, "channels": ch, "rate": rate, "frames": frames,
            "block_align": align, "frames_per_block": PCM_BLOCK_FRAMES, "data": data}


def _cached_decode(ffmpeg, cache_dir, bank, entry, xma, codec, ima_block):
    if not cache_dir:
        return decode_entry(ffmpeg, xma, entry, codec, ima_block)
    key = hashlib.sha1(xma + struct.pack(">IIII", codec, ima_block, entry.format.raw, entry.duration)).hexdigest()[:16]
    p = os.path.join(cache_dir, f"{bank}_{entry.index:03d}_{key}.bin")
    if os.path.exists(p):
        with open(p, "rb") as f:
            hdr = f.read(28)
            c, ch, rate, frames, align, fpb, size = struct.unpack(">7I", hdr)
            data = f.read(size)
        if len(data) == size:
            return {"codec": c, "channels": ch, "rate": rate, "frames": frames, "block_align": align,
                    "frames_per_block": fpb, "data": data, "cached": True}
    d = decode_entry(ffmpeg, xma, entry, codec, ima_block)
    tmp = p + ".tmp"
    with open(tmp, "wb") as f:
        f.write(struct.pack(">7I", d["codec"], d["channels"], d["rate"], d["frames"], d["block_align"],
                            d["frames_per_block"], len(d["data"])))
        f.write(d["data"])
    os.replace(tmp, p)
    return d


# ----------------------------------------------------------------------------- wave banks

def build_wavebank(xwb_path: str, out_path: str, ffmpeg: str, codec: int, streamed: bool | None = None,
                   jobs: int = 8, cache_dir: str | None = None, log=print, decoded_bytes=lambda n: None) -> dict:
    """Decode every entry of an XACT wave bank and write the runtime wave bank (.cmwb)."""
    wb = xact.read_wavebank_header(xwb_path)
    if streamed is None:
        streamed = wb.streaming
    ima_block = IMA_BLOCK_STREAM if streamed else IMA_BLOCK_MEMORY
    bank = os.path.splitext(os.path.basename(xwb_path))[0]
    t0 = time.time()

    def work(entry):
        with open(xwb_path, "rb") as f:
            f.seek(entry.offset)
            xma = f.read(entry.length)
        if entry.format.codec != "XMA":
            raise AudioBuildError(f"{bank}[{entry.index}]: codec {entry.format.codec} not handled")
        return _cached_decode(ffmpeg, cache_dir, bank, entry, xma, codec, ima_block)

    with ThreadPoolExecutor(max(1, jobs)) as ex:
        decoded = []
        for entry, d in zip(wb.entries, ex.map(work, wb.entries)):
            decoded.append(d)
            decoded_bytes(entry.length)
    # FFmpeg's XMA decoder returns 384-640 samples fewer than XACT's Duration, and the IMA
    # encoder pads the last block with silence (no 'fact' chunk through a pipe). The runtime
    # plays XACT's Duration, or all decoded blocks when they are shorter.
    padded_diff = [d["frames"] - e.duration for d, e in zip(decoded, wb.entries)]
    for d, e in zip(decoded, wb.entries):
        d["frames"] = min(d["frames"], e.duration)
    align = STREAM_ALIGN if streamed else MEMORY_ALIGN
    n = len(decoded)
    head = 64 + 32 * n
    data_off = (head + align - 1) // align * align
    table = b""
    blobs = []
    pos = 0
    for d in decoded:
        pos = (pos + align - 1) // align * align
        table += struct.pack(">BBHIIIIIII", d["codec"], d["channels"], d["block_align"], d["rate"], d["frames"],
                             d["frames_per_block"], pos, len(d["data"]), 0, 0)
        blobs.append((pos, d["data"]))
        pos += len(d["data"])
    name = wb.name.encode("latin-1")[:31]
    header = b"CMWB" + struct.pack(">IIII", 1, WB_STREAMED if streamed else 0, n, data_off) + name.ljust(32, b"\0")
    header = header.ljust(64, b"\0")
    tmp = out_path + ".tmp"
    with open(tmp, "wb") as f:
        f.write(header + table)
        f.write(b"\0" * (data_off - head))
        for p, blob in blobs:
            cur = f.tell() - data_off
            if cur < p:
                f.write(b"\0" * (p - cur))
            f.write(blob)
    os.replace(tmp, out_path)
    secs = sum(d["frames"] / d["rate"] for d in decoded)
    pcm_bytes = sum(d["frames"] * d["channels"] * 2 for d in decoded)
    rep = {"bank": bank, "file": os.path.basename(out_path), "entries": n, "streamed": streamed,
           "xact_streaming": wb.streaming, "codec": {CODEC_IMA: "ima", CODEC_PCM16BE: "pcm16"}[codec],
           "xma_bytes": sum(e.length for e in wb.entries), "out_bytes": os.path.getsize(out_path),
           "pcm16_bytes": pcm_bytes, "seconds": round(secs, 1),
           "channels": {str(c): sum(d["channels"] == c for d in decoded) for c in (1, 2)},
           "decoded_blocks_vs_xact_duration": _diff_stats(padded_diff),
           "shorter_than_xact_duration": sum(1 for v in padded_diff if v < 0),
           "loop_regions": sum(1 for e in wb.entries if e.loop_length),
           "cached": sum(1 for d in decoded if d.get("cached")), "build_seconds": round(time.time() - t0, 1)}
    log(json.dumps(rep))
    return rep


def _diff_stats(v):
    if not v:
        return {}
    return {"min": min(v), "max": max(v), "mean": round(sum(v) / len(v), 1)}


# ----------------------------------------------------------------------------- strings

class _Strings:
    def __init__(self):
        self.buf = bytearray()
        self.index = {}

    def add(self, s: str) -> int:
        if s in self.index:
            return self.index[s]
        off = len(self.buf)
        self.buf += s.encode("latin-1") + b"\0"
        self.index[s] = off
        return off


def _cb(v: float) -> int:
    return max(-32768, min(32767, int(round(v))))


# ----------------------------------------------------------------------------- global settings

def build_settings(xgs_path: str, out_path: str) -> dict:
    gs = xact.read_global_settings(open(xgs_path, "rb").read())
    st = _Strings()
    cats = b""
    for c in gs.categories:
        cats += struct.pack(">IHBBHHhBB", st.add(c.name), c.parent, c.max_instances, c.behavior,
                            c.fade_in_ms, c.fade_out_ms, _cb(c.volume_cb), c.visibility, 0)
    vars_ = b""
    for v in gs.variables:
        vars_ += struct.pack(">IB3xfff", st.add(v.name), v.flags, v.init, v.min, v.max)
    rpcs = b""
    pts = b""
    npts = 0
    for r in gs.rpc_curves:
        rpcs += struct.pack(">HHIHH", r.variable, r.parameter, npts, len(r.points), 0)
        for x, y, t in r.points:
            pts += struct.pack(">ffI", x, y, t)
            npts += 1
    head = b"CMGS" + struct.pack(">7I", 1, len(gs.categories), len(gs.variables), len(gs.rpc_curves), npts,
                                 len(st.buf), 0)
    with open(out_path, "wb") as f:
        f.write(head + cats + vars_ + rpcs + pts + bytes(st.buf))
    return {"file": os.path.basename(out_path), "categories": [c.name for c in gs.categories],
            "variables": [v.name for v in gs.variables],
            "rpc_curves": [{"variable": gs.variables[r.variable].name, "parameter": r.parameter,
                            "points": r.points} for r in gs.rpc_curves]}


# ----------------------------------------------------------------------------- sound banks

EV_SIZE = 44


def build_soundbank(xsb_path: str, xgs_path: str, out_path: str, wave_counts: dict | None = None) -> dict:
    """Flatten an XACT sound bank into the runtime's record tables (.cmsb). Wave-table
    variations become one synthetic sound per entry, so a cue is either one sound or a
    weighted list of sounds."""
    sb = xact.read_soundbank_full(open(xsb_path, "rb").read())
    gs = xact.read_global_settings(open(xgs_path, "rb").read())
    curve_by_off = {c.offset: c.index for c in gs.rpc_curves}
    problems = xact.check_soundbank_layout(sb)
    if problems:
        raise AudioBuildError(f"{xsb_path}: layout: {problems}")
    st = _Strings()
    sounds = list(sb.sounds)

    def synth_sound(w: xact.WaveRef) -> int:
        s = xact.Sound(len(sounds), -1, 0, 1, 0.0, 0, 0, 0)
        s.tracks = [xact.Track(0.0, 0, 0xFF, 0, 0, events=[xact.Event(1, 0, 0, waves=[w])])]
        sounds.append(s)
        return s.index

    cue_rec, vent_rec = b"", b""
    nvent = 0
    for c in sb.cues:
        first, count, vtype, var_type, variable, sound = nvent, 0, 0xFF, 0, -1, -1
        if c.variation is None:
            sound = c.sound
        else:
            v = c.variation
            vtype, var_type, variable = v.type, v.variation_type, v.variable
            for en in v.entries:
                si = en.sound if en.sound is not None else synth_sound(en.wave)
                vent_rec += struct.pack(">Iff", si, en.weight_min, en.weight_max)
                nvent += 1
                count += 1
        cue_rec += struct.pack(">IiIHBBhBBHH", st.add(c.name), sound, first, count, vtype, var_type,
                               variable, c.instance_limit, c.behavior, c.fade_in_ms, c.fade_out_ms)
    snd_rec, trk_rec, ev_rec, wave_rec, rpc_rec = b"", b"", b"", b"", b""
    ntrk = nev = nwave = nrpc = 0
    unsupported = {}
    bad_waves = 0
    for s in sounds:
        rpc_first = nrpc
        for code in s.rpc:
            rpc_rec += struct.pack(">H", curve_by_off[code])
            nrpc += 1
        snd_rec += struct.pack(">HhhBBIIHH", s.category, _cb(s.volume_cb), s.pitch, s.priority, len(s.tracks),
                               ntrk, rpc_first, len(s.rpc), 0)
        for t in s.tracks:
            trpc = nrpc
            for code in t.rpc:
                rpc_rec += struct.pack(">H", curve_by_off[code])
                nrpc += 1
            trk_rec += struct.pack(">hBBHHIIHH", _cb(t.volume_cb), t.filter_type, t.filter_q, t.filter_freq,
                                   len(t.events), nev, trpc, len(t.rpc), 0)
            for ev in t.events:
                if ev.type not in xact.PLAY_EVENTS:
                    k = str(xact.EVENT_NAMES.get(ev.type, ev.type))
                    unsupported[k] = unsupported.get(k, 0) + 1
                wfirst = nwave
                for w in ev.waves:
                    if wave_counts and w.index >= wave_counts.get(sb.wave_banks[w.bank], 1 << 30):
                        bad_waves += 1
                    wave_rec += struct.pack(">BBH", w.bank, max(0, min(255, w.weight)), w.index)
                    nwave += 1
                rec = struct.pack(">BBBBIHHIHhhhhH", ev.type, ev.loop_count, ev.variation_type, ev.flags,
                                  ev.timestamp_ms, ev.random_ms, len(ev.waves), wfirst, ev.variation_flags,
                                  ev.min_pitch, ev.max_pitch, _cb(ev.min_volume_cb), _cb(ev.max_volume_cb), 0)
                rec += struct.pack(">ffff", ev.min_freq, ev.max_freq, ev.min_q, ev.max_q)
                assert len(rec) == EV_SIZE, len(rec)
                ev_rec += rec
                nev += 1
            ntrk += 1
    wbn = b"".join(struct.pack(">I", st.add(n)) for n in sb.wave_banks)
    name_off = st.add(sb.name)
    head = b"CMSB" + struct.pack(">12I", 1, len(sb.wave_banks), len(sb.cues), len(sounds), ntrk, nev, nwave,
                                 nvent, nrpc, len(st.buf), name_off, 0)
    with open(out_path, "wb") as f:
        f.write(head + wbn + cue_rec + vent_rec + snd_rec + trk_rec + ev_rec + wave_rec + rpc_rec + bytes(st.buf))
    return {"file": os.path.basename(out_path), "cues": len(sb.cues), "sounds": len(sounds),
            "synthetic_sounds": len(sounds) - len(sb.sounds), "tracks": ntrk, "events": nev, "waves": nwave,
            "variation_entries": nvent, "rpc_refs": nrpc, "unsupported_events": unsupported,
            "wave_refs_out_of_range": bad_waves, "wave_banks": sb.wave_banks}


# ----------------------------------------------------------------------------- whole project

def build_all(sfx_dir: str, out_dir: str, ffmpeg: str = "ffmpeg", codec: str = "ima", jobs: int = 8,
              stream_banks=("music", "track"), cache_dir: str | None = None, log=print, progress=lambda done, total: None) -> dict:
    """Every .xwb/.xsb/.xgs in sfx_dir -> out_dir (runtime files) + a report dict.
    stream_banks: banks the runtime streams from disk (music is a streaming bank in XACT;
    track is an in-memory bank there, 18 x 2 min of stereo stems, too big for PS3 memory)."""
    os.makedirs(out_dir, exist_ok=True)
    if cache_dir:
        os.makedirs(cache_dir, exist_ok=True)
    rep = {"ffmpeg": ffmpeg, "codec": codec, "wave_banks": [], "sound_banks": [], "settings": []}
    xgs = [f for f in sorted(os.listdir(sfx_dir)) if f.endswith(".xgs")]
    for f in xgs:
        rep["settings"].append(build_settings(os.path.join(sfx_dir, f), os.path.join(out_dir, f[:-4] + ".cmgs")))
    counts = {}
    done, total = 0, sum(os.path.getsize(os.path.join(sfx_dir, f)) for f in os.listdir(sfx_dir) if f.endswith(".xwb"))

    def decoded_bytes(n):
        nonlocal done
        done += n
        progress(done, total)
    for f in sorted(os.listdir(sfx_dir)):
        if f.endswith(".xwb"):
            bank = f[:-4]
            r = build_wavebank(os.path.join(sfx_dir, f), os.path.join(out_dir, bank + ".cmwb"), ffmpeg,
                               CODEC_NAMES[codec], streamed=bank in stream_banks, jobs=jobs,
                               cache_dir=cache_dir, log=log, decoded_bytes=decoded_bytes)
            counts[bank] = r["entries"]
            rep["wave_banks"].append(r)
    for f in sorted(os.listdir(sfx_dir)):
        if f.endswith(".xsb") and xgs:
            r = build_soundbank(os.path.join(sfx_dir, f), os.path.join(sfx_dir, xgs[0]),
                                os.path.join(out_dir, f[:-4] + ".cmsb"), counts)
            log(json.dumps(r))
            rep["sound_banks"].append(r)
    return rep
