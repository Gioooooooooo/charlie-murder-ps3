"""XACT 3 (XNA 4.0) wave bank (.xwb) and sound bank (.xsb) readers.

Byte order: the Xbox 360 banks are big-endian (the signature reads "DNBW" / "KBDS" as bytes),
the PC banks little-endian ("WBND" / "SDBK"); both are detected from the signature.

Wave bank (.xwb), field names from the XACT 3 header xact3wb.h:

    WAVEBANKHEADER
      0   u32 dwSignature            'WBND'
      4   u32 dwVersion              (46 = XACT 3.x as used by XNA 4.0)
      8   u32 dwHeaderVersion        (44)
      12  WAVEBANKREGION Segments[5] {u32 dwOffset, u32 dwLength}:
          0 BANKDATA, 1 ENTRYMETADATA, 2 SEEKTABLES, 3 ENTRYNAMES, 4 ENTRYWAVEDATA
    WAVEBANKDATA (at Segments[0])
      u32 dwFlags                    0x1 STREAMING, 0x10000 ENTRYNAMES, 0x20000 COMPACT,
                                     0x40000 SYNC_DISABLED, 0x80000 SEEKTABLES
      u32 dwEntryCount
      char szBankName[64]
      u32 dwEntryMetaDataElementSize (24)
      u32 dwEntryNameElementSize     (64)
      u32 dwAlignment
      u32 CompactFormat              (MINIWAVEFORMAT used by compact banks)
      u64 BuildTime                  (FILETIME)
    WAVEBANKENTRY (dwEntryMetaDataElementSize bytes each, at Segments[1])
      u32 dwFlagsAndDuration         dwFlags:4 (bits 0..3), Duration:28 (bits 4..31, samples)
      u32 Format                     MINIWAVEFORMAT, see below
      u32 PlayRegion.dwOffset        relative to Segments[4].dwOffset
      u32 PlayRegion.dwLength
      u32 LoopRegion.dwStartSample
      u32 LoopRegion.dwTotalSamples

    MINIWAVEFORMAT (one u32, bit fields from bit 0):
      wFormatTag:2 (0 PCM, 1 XMA, 2 ADPCM, 3 WMA), nChannels:3, nSamplesPerSec:18,
      wBlockAlign:8, wBitsPerSample:1 (0 = 8-bit, 1 = 16-bit; PCM only)

On the 360 each u32 is simply stored big-endian; the bit-field positions within the value are
the same as on the PC (checked: every entry of the game's four banks then decodes to XMA
with 1 or 2 channels, as expected for the 360, and the entry table accounts for the file up
to its last byte). The stored rates of many XMA entries sit slightly off 44100 Hz; they are
reported as stored.
For ADPCM, wBlockAlign holds (block align / channels) - 22 (xact3wb.h), so the real block
align is (wBlockAlign + 22) * nChannels and samples per block = (align/ch - 7) * 2 + 2.

Sound bank (.xsb), layout as read by MonoGame's SoundBank (field names ours where MonoGame
has none); offsets are file offsets:

      0   u32 'SDBK'
      4   u16 tool version (46), u16 format version (43), u16 crc
      10  u32 last modified low, u32 last modified high
      18  u8  platform (3 here)
      19  u16 simple cue count, u16 complex cue count, u16 (unknown), u16 total cue count
      27  u8  wave bank count
      28  u16 sound count, u16 (unknown), u16 cue name table length
      34  u32 simple cues offset, u32 complex cues offset, u32 cue names offset,
          u32 (unknown), u32 variation tables offset, u32 (unknown),
          u32 wave bank name table offset, u32 cue name hash table offset,
          u32 cue name hash values offset, u32 sounds offset
      74  char[64] sound bank name
    wave bank name table: 64-byte names
    cue name hash values: per cue (simple cues first, then complex) {u32 name offset, u16}
    simple cue: {u8 flags, u32 sound offset}
    complex cue: {u8 flags; flags & 4: u32 sound offset, u32 (unknown);
                  else u32 variation table offset, u32 transition table offset;
                  u8 instance limit, u16 fade in, u16 fade out, u8 instance flags}
    sound: {u8 flags (bit 0 = complex), u16 category, u8 volume, u16 pitch, u8 priority,
            u16 entry length; simple: u16 track (wave index), u8 wave bank index;
            complex: u8 clip count; ...}

Only cue names, cue kinds and the wave of simple sounds are decoded; complex sounds (clips
and events) and variation tables are listed by offset only.
"""
from __future__ import annotations

import struct
from dataclasses import dataclass, field

CODECS = {0: "PCM", 1: "XMA", 2: "ADPCM", 3: "WMA"}
SEGMENTS = ["BANKDATA", "ENTRYMETADATA", "SEEKTABLES", "ENTRYNAMES", "ENTRYWAVEDATA"]
WB_FLAG_STREAMING = 0x1
WB_FLAG_ENTRYNAMES = 0x10000
WB_FLAG_COMPACT = 0x20000
WB_FLAG_SEEKTABLES = 0x80000


class XactError(Exception):
    pass


@dataclass
class MiniWaveFormat:
    raw: int

    tag = property(lambda s: s.raw & 3)
    channels = property(lambda s: (s.raw >> 2) & 7)
    rate = property(lambda s: (s.raw >> 5) & 0x3FFFF)
    block_align_field = property(lambda s: (s.raw >> 23) & 0xFF)
    bits_flag = property(lambda s: (s.raw >> 31) & 1)

    @property
    def codec(self):
        return CODECS[self.tag]

    @property
    def bits_per_sample(self):
        if self.tag == 0:
            return 16 if self.bits_flag else 8
        if self.tag == 2:
            return 4
        return 16  # XMA and WMA decode to 16-bit

    @property
    def block_align(self):
        if self.tag == 2:
            return (self.block_align_field + 22) * self.channels
        if self.tag == 0:
            return self.channels * self.bits_per_sample // 8
        return self.block_align_field

    def describe(self):
        return f"{self.codec} {self.channels}ch {self.rate}Hz"


@dataclass
class WaveEntry:
    index: int
    flags: int
    duration: int          # samples
    format: MiniWaveFormat
    offset: int            # absolute file offset of the data
    length: int
    loop_start: int
    loop_length: int
    name: str | None = None


@dataclass
class WaveBank:
    big_endian: bool
    version: int
    header_version: int
    segments: list
    flags: int
    name: str
    entry_meta_size: int
    entry_name_size: int
    alignment: int
    compact_format: int
    build_time: int
    entries: list = field(default_factory=list)

    @property
    def streaming(self):
        return bool(self.flags & WB_FLAG_STREAMING)


def _endian(sig: bytes, le_sig: bytes):
    if sig == le_sig:
        return "<"
    if sig == le_sig[::-1]:
        return ">"
    raise XactError(f"bad signature {sig!r}")


def read_wavebank(data: bytes) -> WaveBank:
    e = _endian(data[:4], b"WBND")
    ver, hver = struct.unpack_from(e + "II", data, 4)
    if ver < 42:
        raise XactError(f"wave bank version {ver} not supported (needs XACT 3, >= 42)")
    segs = [struct.unpack_from(e + "II", data, 12 + 8 * i) for i in range(5)]
    bo = segs[0][0]
    flags, count = struct.unpack_from(e + "II", data, bo)
    name = data[bo + 8:bo + 72].split(b"\0", 1)[0].decode("latin-1")
    meta, nsize, align, compact = struct.unpack_from(e + "IIII", data, bo + 72)
    build = struct.unpack_from(e + "Q", data, bo + 88)[0]
    wb = WaveBank(e == ">", ver, hver, segs, flags, name, meta, nsize, align, compact, build)
    if flags & WB_FLAG_COMPACT:
        raise XactError("compact wave banks are not supported")
    mo = segs[1][0]
    data_base = segs[4][0]
    names_base = segs[3][0] if flags & WB_FLAG_ENTRYNAMES and segs[3][1] else None
    for i in range(count):
        o = mo + i * meta
        fd, fmt, off, ln, ls, lt = struct.unpack_from(e + "6I", data, o)
        ent = WaveEntry(i, fd & 0xF, fd >> 4, MiniWaveFormat(fmt), data_base + off, ln, ls, lt)
        if names_base is not None:
            ent.name = data[names_base + i * nsize:names_base + (i + 1) * nsize].split(b"\0", 1)[0].decode("latin-1")
        wb.entries.append(ent)
    return wb


def read_wavebank_header(path: str) -> WaveBank:
    """Read only the header and entry table of a (possibly huge) .xwb file."""
    with open(path, "rb") as f:
        head = f.read(12 + 40)
        e = _endian(head[:4], b"WBND")
        segs = [struct.unpack_from(e + "II", head, 12 + 8 * i) for i in range(5)]
        end = max(s[0] + s[1] for s in segs[:4])
        f.seek(0)
        buf = f.read(end)
    return read_wavebank(buf)


@dataclass
class Cue:
    index: int
    name: str
    kind: str                  # 'simple' or 'complex'
    flags: int
    sound_offset: int | None = None
    variation_offset: int | None = None
    sound: dict | None = None  # decoded sound header (simple cues / complex cues with a sound)


@dataclass
class SoundBank:
    big_endian: bool
    tool_version: int
    format_version: int
    platform: int
    name: str
    wave_banks: list
    cues: list
    sound_count: int


def _read_sound(data, e, off):
    flags = data[off]
    category, = struct.unpack_from(e + "H", data, off + 1)
    volume = data[off + 3]
    pitch, = struct.unpack_from(e + "h", data, off + 4)
    priority = data[off + 6]
    length, = struct.unpack_from(e + "H", data, off + 7)
    s = {"offset": off, "flags": flags, "category": category, "volume": volume,
         "pitch": pitch, "priority": priority, "entry_length": length,
         "complex": bool(flags & 1)}
    if flags & 1:
        s["clip_count"] = data[off + 9]
    else:
        track, = struct.unpack_from(e + "H", data, off + 9)
        s["track"] = track
        s["wave_bank"] = data[off + 11]
    return s


def read_soundbank(data: bytes) -> SoundBank:
    e = _endian(data[:4], b"SDBK")
    tool, fmt, _crc = struct.unpack_from(e + "HHH", data, 4)
    platform = data[18]
    n_simple, n_complex, _u, n_total = struct.unpack_from(e + "HHHH", data, 19)
    n_wb = data[27]
    n_sounds, _u2, name_len = struct.unpack_from(e + "HHH", data, 28)
    (simple_off, complex_off, names_off, _u3, var_off, _u4, wbnames_off, hash_off, hashvals_off,
     sounds_off) = struct.unpack_from(e + "10I", data, 34)
    name = data[74:138].split(b"\0", 1)[0].decode("latin-1")
    if n_simple + n_complex != n_total:
        raise XactError("cue counts do not add up")
    if names_off + name_len > len(data):
        raise XactError("cue name table past the end")
    wbs = [data[wbnames_off + 64 * i:wbnames_off + 64 * (i + 1)].split(b"\0", 1)[0].decode("latin-1")
           for i in range(n_wb)]
    names = []
    for i in range(n_total):
        noff, _x = struct.unpack_from(e + "IH", data, hashvals_off + 6 * i)
        names.append(data[noff:data.index(b"\0", noff)].decode("latin-1"))
    cues = []
    for i in range(n_simple):
        flags = data[simple_off + 5 * i]
        so, = struct.unpack_from(e + "I", data, simple_off + 5 * i + 1)
        c = Cue(i, names[i], "simple", flags, sound_offset=so)
        c.sound = _read_sound(data, e, so)
        cues.append(c)
    pos = complex_off
    for j in range(n_complex):
        flags = data[pos]
        a, b = struct.unpack_from(e + "II", data, pos + 1)
        c = Cue(n_simple + j, names[n_simple + j], "complex", flags)
        if flags & 4:
            c.sound_offset = a
            c.sound = _read_sound(data, e, a)
        else:
            c.variation_offset = a
        cues.append(c)
        pos += 15
    return SoundBank(e == ">", tool, fmt, platform, name, wbs, cues, n_sounds)


def read_global_settings_header(data: bytes) -> dict:
    """.xgs: only the signature, versions and byte order ('XGSF')."""
    e = _endian(data[:4], b"XGSF")
    tool, fmt = struct.unpack_from(e + "HH", data, 4)
    return {"big_endian": e == ">", "tool_version": tool, "format_version": fmt}


# =====================================================================================
# Full parse: global settings (categories, variables, RPC curves) and sound banks
# (sounds, tracks, events, variation tables). Field order and sizes follow FAudio's FACT
# (FACT_internal.c), which reads both byte orders; every structure below is checked
# against the file layout (sections are contiguous and entry lengths add up), see
# check_soundbank_layout().
# =====================================================================================

import math

# RPC parameters (XACT): 0 volume, 1 pitch, 2 reverb send, 3 filter frequency, 4 filter Q
RPC_VOLUME, RPC_PITCH, RPC_REVERB, RPC_FILTER_FREQ, RPC_FILTER_Q = range(5)

EVENT_NAMES = {0: "stop", 1: "play_wave", 3: "play_wave_track_variation",
               4: "play_wave_effect_variation", 6: "play_wave_track_effect_variation",
               7: "pitch", 8: "volume", 9: "marker", 16: "pitch_repeating",
               17: "volume_repeating", 18: "marker_repeating"}
PLAY_EVENTS = (1, 3, 4, 6)


def volbyte_to_cb(b: int) -> float:
    """XACT volume byte -> hundredths of a dB. FACT's fit of the XACT builder's table:
    3969 * log10(b / 28240) + 8715 (180 -> 0 dB, 255 -> +6 dB, 90 -> -11.9 dB)."""
    if b <= 0:
        return -9600.0
    return max(-9600.0, min(600.0, 3969.0 * math.log10(b / 28240.0) + 8715.0))


@dataclass
class Category:
    index: int
    name: str
    max_instances: int       # 0xff = no limit
    fade_in_ms: int
    fade_out_ms: int
    instance_flags: int      # crossfade type (bits 0-2), max instance behavior (bits 3-7)
    parent: int              # 0xffff = none
    volume_cb: float
    visibility: int          # 1 background music, 2 public

    @property
    def behavior(self):
        return self.instance_flags >> 3


@dataclass
class Variable:
    index: int
    name: str
    flags: int               # 1 public, 2 read-only, 4 cue instance (not global), 8 reserved
    init: float
    min: float
    max: float

    @property
    def is_global(self):
        return not (self.flags & 4)


@dataclass
class RpcCurve:
    index: int
    offset: int              # file offset: sound banks refer to curves by this value
    variable: int
    parameter: int
    points: list             # [(x, y, type)], type 0 linear, 1 fast, 2 slow, 3 sin/cos


@dataclass
class GlobalSettings:
    big_endian: bool
    content_version: int
    tool_version: int
    categories: list
    variables: list
    rpc_curves: list
    dsp_presets: int


def read_global_settings(data: bytes) -> GlobalSettings:
    """.xgs (XGSF): categories, variables and RPC curves (layout as read by FACT/MonoGame)."""
    e = _endian(data[:4], b"XGSF")
    content, tool = struct.unpack_from(e + "HH", data, 4)
    n_cats, n_vars, _h1, _h2, n_rpc, n_dsp_presets, _n_dsp_params = struct.unpack_from(e + "7H", data, 0x13)
    (cats_off, vars_off, _cat_hash, cat_name_idx, _var_hash, var_name_idx, _cat_names, _var_names,
     rpc_off, _dsp_presets_off, _dsp_params_off) = struct.unpack_from(e + "11I", data, 0x21)

    def name_at(index_off, i):
        noff, = struct.unpack_from(e + "I", data, index_off + 6 * i)
        return data[noff:data.index(b"\0", noff)].decode("latin-1")

    cats = []
    for i in range(n_cats):
        o = cats_off + 10 * i
        maxi = data[o]
        fin, fout = struct.unpack_from(e + "HH", data, o + 1)
        iflags = data[o + 5]
        parent, = struct.unpack_from(e + "H", data, o + 6)
        cats.append(Category(i, name_at(cat_name_idx, i), maxi, fin, fout, iflags, parent,
                             volbyte_to_cb(data[o + 8]), data[o + 9]))
    vars_ = []
    for i in range(n_vars):
        o = vars_off + 13 * i
        flags = data[o]
        init, vmin, vmax = struct.unpack_from(e + "fff", data, o + 1)
        vars_.append(Variable(i, name_at(var_name_idx, i), flags, init, vmin, vmax))
    curves = []
    o = rpc_off
    for i in range(n_rpc if rpc_off != 0xFFFFFFFF else 0):
        start = o
        var, = struct.unpack_from(e + "H", data, o)
        npts = data[o + 2]
        param, = struct.unpack_from(e + "H", data, o + 3)
        o += 5
        pts = []
        for _ in range(npts):
            x, y = struct.unpack_from(e + "ff", data, o)
            pts.append((x, y, data[o + 8]))
            o += 9
        curves.append(RpcCurve(i, start, var, param, pts))
    return GlobalSettings(e == ">", content, tool, cats, vars_, curves, n_dsp_presets)


@dataclass
class WaveRef:
    bank: int
    index: int
    weight: int = 255        # max - min weight byte (track variations)


@dataclass
class Event:
    type: int
    timestamp_ms: int
    random_ms: int
    flags: int = 0
    loop_count: int = 0      # 255 = forever
    position: int = 0
    angle: int = 0
    waves: list = field(default_factory=list)      # [WaveRef]
    variation_type: int = 0  # track variations: 0 ordered, 1 ordered from random, 2 random,
                             # 3 random without immediate repeats, 4 shuffle
    new_wave_on_loop: bool = False
    min_pitch: int = 0       # cents
    max_pitch: int = 0
    min_volume_cb: float = 0.0
    max_volume_cb: float = 0.0
    min_freq: float = 0.0
    max_freq: float = 0.0
    min_q: float = 0.0
    max_q: float = 0.0
    variation_flags: int = 0
    value: dict | None = None  # pitch/volume/marker/stop event settings


@dataclass
class Track:
    volume_cb: float
    code: int
    filter_type: int         # 0 low pass, 2 high pass (FACT), 0xff = no filter
    filter_q: int            # Q * 3
    filter_freq: int
    rpc: list = field(default_factory=list)
    events: list = field(default_factory=list)


@dataclass
class Sound:
    index: int
    offset: int
    flags: int
    category: int
    volume_cb: float
    pitch: int               # cents
    priority: int
    entry_length: int
    rpc: list = field(default_factory=list)     # RPC curve file offsets (.xgs)
    dsp: list = field(default_factory=list)
    tracks: list = field(default_factory=list)

    @property
    def complex(self):
        return bool(self.flags & 1)


@dataclass
class VariationEntry:
    sound: int | None        # sound index (sound / interactive tables)
    wave: WaveRef | None     # wave (wave / compact wave tables)
    weight_min: float
    weight_max: float


@dataclass
class VariationTable:
    offset: int
    type: int                # 0 wave, 1 sound, 3 interactive, 4 compact wave
    variation_type: int      # bits 0-2 of the flags: ordered, random, ...
    variable: int
    entries: list


@dataclass
class FullCue:
    index: int
    name: str
    flags: int
    sound: int | None        # index into sounds (flags & 4)
    variation: VariationTable | None
    instance_limit: int = 0xFF
    fade_in_ms: int = 0
    fade_out_ms: int = 0
    behavior: int = 0        # 0 fail, 1 queue, 2 replace oldest, 3 quietest, 4 lowest priority
    crossfade: int = 0


@dataclass
class FullSoundBank:
    big_endian: bool
    name: str
    wave_banks: list
    sounds: list
    cues: list
    layout: dict             # section offsets as parsed (for check_soundbank_layout)


def _parse_events(data, e, o, se_variation):
    n = data[o]
    o += 1
    events = []
    for _ in range(n):
        info, rnd = struct.unpack_from(e + "IH", data, o)
        sep = data[o + 6]
        if sep != 0xFF:
            raise XactError(f"event separator 0x{sep:02x} at 0x{o + 6:x}")
        o += 7
        ev = Event(info & 0x1F, (info >> 5) & 0xFFFF, rnd)
        t = ev.type
        if t == 0:
            ev.value = {"flags": data[o]}
            o += 1
        elif t in (1, 4):
            ev.flags = data[o]
            track, = struct.unpack_from(e + "H", data, o + 1)
            ev.waves = [WaveRef(data[o + 3], track)]
            ev.loop_count = data[o + 4]
            ev.position, ev.angle = struct.unpack_from(e + "HH", data, o + 5)
            o += 9
        elif t in (3, 6):
            ev.flags = data[o]
            ev.loop_count = data[o + 1]
            ev.position, ev.angle = struct.unpack_from(e + "HH", data, o + 2)
            o += 6
        if t in (4, 6):
            ev.min_pitch, ev.max_pitch = struct.unpack_from(e + "hh", data, o)
            ev.min_volume_cb = volbyte_to_cb(data[o + 4])
            ev.max_volume_cb = volbyte_to_cb(data[o + 5])
            ev.min_freq, ev.max_freq, ev.min_q, ev.max_q = struct.unpack_from(e + "ffff", data, o + 6)
            ev.variation_flags, = struct.unpack_from(e + "H", data, o + 22)
            o += 24
        if t in (3, 6):
            word, = struct.unpack_from(e + "I", data, o)
            count, more = se_variation(word)
            ev.variation_type = more & 0x0F
            ev.new_wave_on_loop = bool(more & 0x40)
            o += 8
            ev.waves = []
            for _ in range(count):
                track, = struct.unpack_from(e + "H", data, o)
                ev.waves.append(WaveRef(data[o + 2], track, data[o + 4] - data[o + 3]))
                o += 5
        elif t in (7, 8, 16, 17):
            settings = data[o]
            o += 1
            if settings & 1:   # ramp
                iv, sl, sd = struct.unpack_from(e + "fff", data, o)
                dur, = struct.unpack_from(e + "H", data, o + 12)
                ev.value = {"ramp": True, "initial": iv, "slope": sl * 100, "slope_delta": sd, "duration": dur}
                o += 14
            else:              # equation
                eflags = data[o]
                v1, v2 = struct.unpack_from(e + "ff", data, o + 1)
                o += 14
                ev.value = {"ramp": False, "flags": eflags, "value1": v1, "value2": v2}
                if t in (16, 17):
                    ev.value["repeats"], ev.value["frequency"] = struct.unpack_from(e + "HH", data, o)
                    o += 4
        elif t in (9, 18):
            marker, = struct.unpack_from(e + "I", data, o)
            ev.value = {"marker": marker}
            o += 4
            if t == 18:
                ev.value["repeats"], ev.value["frequency"] = struct.unpack_from(e + "HH", data, o)
                o += 4
        elif t not in (0, 1, 3, 4, 6):
            raise XactError(f"unknown event type {t} at 0x{o:x}")
        events.append(ev)
    return events, o


def _parse_sound(data, e, o, index, se_variation):
    start = o
    flags = data[o]
    cat, = struct.unpack_from(e + "H", data, o + 1)
    vol = volbyte_to_cb(data[o + 3])
    pitch, = struct.unpack_from(e + "h", data, o + 4)
    prio = data[o + 6]
    length, = struct.unpack_from(e + "H", data, o + 7)
    o += 9
    s = Sound(index, start, flags, cat, vol, pitch, prio, length)
    if flags & 1:
        ntracks = data[o]
        o += 1
        s.tracks = [Track(0.0, 0, 0xFF, 0, 0) for _ in range(ntracks)]
    else:
        track, = struct.unpack_from(e + "H", data, o)
        wb = data[o + 2]
        o += 3
        s.tracks = [Track(0.0, 0, 0xFF, 0, 0, events=[Event(1, 0, 0, waves=[WaveRef(wb, track)])])]
    if flags & 0x0E:
        rstart = o
        rlen, = struct.unpack_from(e + "H", data, o)
        o += 2
        if flags & 2:
            n = data[o]
            s.rpc = list(struct.unpack_from(e + f"{n}I", data, o + 1))
            o += 1 + 4 * n
        if flags & 4:
            for t in s.tracks:
                n = data[o]
                t.rpc = list(struct.unpack_from(e + f"{n}I", data, o + 1))
                o += 1 + 4 * n
        o = rstart + rlen
    if flags & 0x10:
        n = data[o + 2]
        s.dsp = list(struct.unpack_from(e + f"{n}I", data, o + 3))
        o += 3 + 4 * n
    if flags & 1:
        for t in s.tracks:
            t.volume_cb = volbyte_to_cb(data[o])
            t.code, fdata, t.filter_freq = struct.unpack_from(e + "IHH", data, o + 1)
            t.filter_type = (fdata >> 1) & 0x02 if fdata & 1 else 0xFF
            t.filter_q = (fdata >> 8) & 0xFF
            o += 9
        for t in s.tracks:
            if o != t.code:
                raise XactError(f"sound {index}: track events at 0x{o:x}, expected 0x{t.code:x}")
            t.events, o = _parse_events(data, e, o, se_variation)
    if o != start + length:
        raise XactError(f"sound {index} at 0x{start:x}: parsed {o - start} bytes, entry length {length}")
    return s, o


def _variation_word_order(data, e):
    """How a u16 count + flags pair packed in a u32 reads in this byte order. PC banks store
    the u32 little-endian (count in the low half); FACT reads 360 banks with the same u32
    rule. Returned as a function word -> (count, flags)."""
    return lambda w: (w & 0xFFFF, (w >> 16) & 0xFFFF)


def read_soundbank_full(data: bytes) -> FullSoundBank:
    e = _endian(data[:4], b"SDBK")
    n_simple, n_complex, _u, n_total = struct.unpack_from(e + "HHHH", data, 19)
    n_wb = data[27]
    n_sounds, = struct.unpack_from(e + "H", data, 28)
    (simple_off, complex_off, names_off, _u3, var_off, trans_off, wbnames_off, hash_off, hashvals_off,
     sounds_off) = struct.unpack_from(e + "10I", data, 34)
    name = data[74:138].split(b"\0", 1)[0].decode("latin-1")
    wbs = [data[wbnames_off + 64 * i:wbnames_off + 64 * (i + 1)].split(b"\0", 1)[0].decode("latin-1")
           for i in range(n_wb)]
    word = _variation_word_order(data, e)
    sounds = []
    by_off = {}
    o = sounds_off
    for i in range(n_sounds):
        s, o = _parse_sound(data, e, o, i, word)
        by_off[s.offset] = i
        sounds.append(s)
    sounds_end = o
    names = []
    for i in range(n_total):
        noff, = struct.unpack_from(e + "I", data, hashvals_off + 6 * i)
        names.append(data[noff:data.index(b"\0", noff)].decode("latin-1"))
    cues = []
    for i in range(n_simple):
        flags = data[simple_off + 5 * i]
        so, = struct.unpack_from(e + "I", data, simple_off + 5 * i + 1)
        if so not in by_off:
            raise XactError(f"simple cue {i}: no sound at 0x{so:x}")
        cues.append(FullCue(i, names[i], flags, by_off[so], None))
    o = complex_off
    var_tables = {}
    for j in range(n_complex):
        flags = data[o]
        code, trans = struct.unpack_from(e + "II", data, o + 1)
        limit = data[o + 9]
        fin, fout = struct.unpack_from(e + "HH", data, o + 10)
        iflags = data[o + 14]
        c = FullCue(n_simple + j, names[n_simple + j], flags, None, None, limit, fin, fout, iflags >> 3, iflags & 7)
        if flags & 4:
            if code not in by_off:
                raise XactError(f"complex cue {j}: no sound at 0x{code:x}")
            c.sound = by_off[code]
        else:
            var_tables.setdefault(code, []).append(c)
        cues.append(c)
        o += 15
    # variation tables: contiguous from var_off
    o = var_off
    for code in sorted(var_tables):
        if o != code:
            raise XactError(f"variation table at 0x{code:x}, expected 0x{o:x}")
        w, = struct.unpack_from(e + "I", data, o)
        count, vflags = word(w)
        variable, = struct.unpack_from(e + "h", data, o + 6)
        ttype = (vflags >> 3) & 7
        o += 8
        entries = []
        for _ in range(count):
            if ttype == 0:
                track, = struct.unpack_from(e + "H", data, o)
                entries.append(VariationEntry(None, WaveRef(data[o + 2], track), data[o + 3] / 255.0, data[o + 4] / 255.0))
                o += 5
            elif ttype == 1:
                so, = struct.unpack_from(e + "I", data, o)
                entries.append(VariationEntry(by_off[so], None, data[o + 4] / 255.0, data[o + 5] / 255.0))
                o += 6
            elif ttype == 3:
                so, = struct.unpack_from(e + "I", data, o)
                vmin, vmax = struct.unpack_from(e + "ff", data, o + 4)
                entries.append(VariationEntry(by_off[so], None, vmin, vmax))
                o += 16
            elif ttype == 4:
                track, = struct.unpack_from(e + "H", data, o)
                entries.append(VariationEntry(None, WaveRef(data[o + 2], track), 0.0, 1.0))
                o += 3
            else:
                raise XactError(f"variation table type {ttype} at 0x{code:x}")
        vt = VariationTable(code, ttype, vflags & 7, variable, entries)
        for c in var_tables[code]:
            c.variation = vt
    layout = {"sounds": (sounds_off, sounds_end), "simple_cues": simple_off, "complex_cues": complex_off,
              "variations": (var_off, o if var_tables else var_off), "transitions": trans_off,
              "cue_hash": hash_off, "cue_names": names_off, "n_simple": n_simple, "n_complex": n_complex}
    return FullSoundBank(e == ">", name, wbs, sounds, cues, layout)


def check_soundbank_layout(sb: FullSoundBank) -> list:
    """Problems with the section layout FACT asserts: sounds end where the simple cues start,
    the simple cues (5 bytes) end at the complex cues (15 bytes), and those end at the
    variation tables (or the cue hash table when there are none)."""
    L = sb.layout
    out = []
    after_sounds = L["simple_cues"] if L["n_simple"] else L["complex_cues"]
    if L["sounds"][1] != after_sounds:
        out.append(f"sounds end at 0x{L['sounds'][1]:x}, next section at 0x{after_sounds:x}")
    if L["n_simple"] and L["n_complex"] and L["simple_cues"] + 5 * L["n_simple"] != L["complex_cues"]:
        out.append("simple cues do not end at the complex cues")
    end_cues = (L["complex_cues"] + 15 * L["n_complex"]) if L["n_complex"] else L["simple_cues"] + 5 * L["n_simple"]
    nxt = L["variations"][0] if L["variations"][1] != L["variations"][0] else L["cue_hash"]
    if end_cues != nxt:
        out.append(f"cues end at 0x{end_cues:x}, next section at 0x{nxt:x}")
    if L["variations"][1] != L["variations"][0] and L["variations"][1] != L["cue_hash"]:
        out.append(f"variation tables end at 0x{L['variations'][1]:x}, cue hash at 0x{L['cue_hash']:x}")
    return out
