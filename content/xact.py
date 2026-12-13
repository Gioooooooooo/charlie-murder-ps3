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
