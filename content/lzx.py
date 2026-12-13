"""LZX decompression for XNB files (XMemCompress framing).

The LZX core is adapted from the LZX decoder in GugaView (gugaview/loader/lzx.py, the
author's own project), which itself follows libmspack's lzxd. Changes for XNB:

* the decoder is stateful across *chunks*: an XNB stream is a sequence of chunks, each
  holding the compressed bits of exactly one output frame (32 KiB unless stated otherwise).
  The bit buffer restarts at every chunk while the LZX state (trees, R0-R2, the current
  block) carries over -- the same model as XNA's and MonoGame's LzxDecoder;
* the window is 64 KiB (16 window bits), which is what XNA's content pipeline uses;
  the whole output is kept, so it doubles as the window;
* the inner loop is written for speed in CPython (local variables, flat lookup tables).

XNB chunk framing (big-endian, unlike the rest of the XNB header):

    hi = byte, lo = byte
    if hi == 0xFF:  frame_size = (lo << 8) | byte ; block_size = u16be     (5-byte header)
    else:           frame_size = 0x8000           ; block_size = (hi << 8) | lo  (2-byte header)
    then block_size bytes of LZX bitstream that decode to frame_size bytes.
"""
from __future__ import annotations

import struct

NUM_CHARS = 256
NUM_SECONDARY_LENGTHS = 249
FRAME_SIZE = 32768
POSITION_SLOTS = {15: 30, 16: 32, 17: 34, 18: 36, 19: 38, 20: 42, 21: 50}

EXTRA_BITS = []
_j = 0
for _i in range(0, 52, 2):
    EXTRA_BITS += [_j, _j]
    if _i != 0 and _j < 17:
        _j += 1
POSITION_BASE = []
_j = 0
for _i in range(51):
    POSITION_BASE.append(_j)
    _j += 1 << EXTRA_BITS[_i]
del _i, _j

_MASKS = [(1 << i) - 1 for i in range(64)]
_EMPTY = (0, None, None)


class LzxError(Exception):
    pass


def _build_table(lens):
    """Canonical Huffman decode table: (maxlen, sym[], len[]) indexed by the next maxlen bits."""
    maxlen = max(lens) if lens else 0
    if maxlen == 0:
        return _EMPTY
    size = 1 << maxlen
    syms = [0] * size
    lns = [0] * size
    code = 0
    by_len = sorted((l_, s) for s, l_ in enumerate(lens) if l_)
    cur = 1
    for ln, sym in by_len:
        while cur < ln:
            code <<= 1
            cur += 1
        shift = maxlen - ln
        span = 1 << shift
        start = code << shift
        if start + span > size:
            raise LzxError("over-subscribed Huffman table")
        syms[start:start + span] = [sym] * span
        lns[start:start + span] = [ln] * span
        code += 1
    return maxlen, syms, lns


class _Bits:
    """LZX bit reader: 16-bit little-endian words, consumed MSB first."""
    __slots__ = ("raw", "words", "wp", "buf", "left")

    def __init__(self, chunk: bytes):
        self.raw = chunk
        if len(chunk) & 1:
            chunk = chunk + b"\0"
        self.words = struct.unpack("<%dH" % (len(chunk) // 2), chunk) + (0,) * 8
        self.wp = 0
        self.buf = 0
        self.left = 0

    def read(self, k):
        if k == 0:
            return 0
        while self.left < k:
            self.buf = ((self.buf & _MASKS[self.left]) << 16) | self.words[self.wp]
            self.wp += 1
            self.left += 16
        self.left -= k
        return (self.buf >> self.left) & _MASKS[k]

    def decode(self, table):
        maxlen, syms, lns = table
        if syms is None:
            raise LzxError("empty Huffman table used")
        while self.left < maxlen:
            self.buf = ((self.buf & _MASKS[self.left]) << 16) | self.words[self.wp]
            self.wp += 1
            self.left += 16
        idx = (self.buf >> (self.left - maxlen)) & _MASKS[maxlen]
        ln = lns[idx]
        if ln == 0:
            raise LzxError("bad Huffman code")
        self.left -= ln
        return syms[idx]

    def consumed_bits(self):
        return self.wp * 16 - self.left


def _read_lengths(bits, lens, first, last):
    pre = _build_table([bits.read(4) for _ in range(20)])
    x = first
    while x < last:
        z = bits.decode(pre)
        if z == 17:
            y = bits.read(4) + 4
            lens[x:x + y] = [0] * y
            x += y
        elif z == 18:
            y = bits.read(5) + 20
            lens[x:x + y] = [0] * y
            x += y
        elif z == 19:
            y = bits.read(1) + 4
            z = bits.decode(pre)
            z = lens[x] - z
            if z < 0:
                z += 17
            lens[x:x + y] = [z] * y
            x += y
        else:
            z = lens[x] - z
            if z < 0:
                z += 17
            lens[x] = z
            x += 1


class LzxDecoder:
    """Stateful LZX decoder; feed it one compressed chunk per output frame with frame()."""

    def __init__(self, window_bits: int = 16):
        if window_bits not in POSITION_SLOTS:
            raise LzxError(f"unsupported LZX window bits {window_bits}")
        self.main_elements = NUM_CHARS + (POSITION_SLOTS[window_bits] << 3)
        self.main_lens = [0] * (NUM_CHARS + 50 * 8)
        self.len_lens = [0] * NUM_SECONDARY_LENGTHS
        self.out = bytearray()
        self.R = [1, 1, 1]
        self.block_type = 0
        self.block_remaining = 0
        self.block_length = 0
        self.main = self.length = self.aligned = _EMPTY
        self.header_read = False
        self.intel_filesize = 0

    def frame(self, chunk: bytes, frame_size: int) -> None:
        bits = _Bits(chunk)
        out = self.out
        frame_start = len(out)
        raw_pos = 0  # byte position inside the chunk while copying an uncompressed block
        if not self.header_read:
            if bits.read(1):
                self.intel_filesize = (bits.read(16) << 16) | bits.read(16)
            self.header_read = True
        R0, R1, R2 = self.R
        todo = frame_size
        words = bits.words
        masks = _MASKS
        while todo > 0:
            if self.block_remaining == 0:
                if self.block_type == 3:
                    # end of an uncompressed block: skip the pad byte, restart the bit reader there
                    if self.block_length & 1:
                        raw_pos += 1
                    if raw_pos & 1:
                        raise LzxError("uncompressed block left the stream at an odd byte")
                    bits.wp, bits.buf, bits.left = raw_pos // 2, 0, 0
                self.block_type = bt = bits.read(3)
                self.block_remaining = self.block_length = (bits.read(16) << 8) | bits.read(8)
                if bt == 2:
                    self.aligned = _build_table([bits.read(3) for _ in range(8)])
                if bt in (1, 2):
                    _read_lengths(bits, self.main_lens, 0, 256)
                    _read_lengths(bits, self.main_lens, 256, self.main_elements)
                    self.main = _build_table(self.main_lens[:self.main_elements])
                    _read_lengths(bits, self.len_lens, 0, NUM_SECONDARY_LENGTHS)
                    self.length = _build_table(self.len_lens)
                elif bt == 3:
                    # align to 16 bits (1..16 bits are dropped, never 0), then R0..R2 raw LE
                    c = bits.consumed_bits()
                    raw_pos = (c // 16 + 1) * 2 if c % 16 == 0 else ((c + 15) // 16) * 2
                    R0, R1, R2 = struct.unpack_from("<III", bits.raw, raw_pos)
                    raw_pos += 12
                else:
                    raise LzxError(f"bad LZX block type {bt}")
            this_run = min(self.block_remaining, todo)
            todo -= this_run
            self.block_remaining -= this_run
            if self.block_type == 3:
                piece = bits.raw[raw_pos:raw_pos + this_run]
                if len(piece) != this_run:
                    raise LzxError("uncompressed block runs past the chunk")
                out += piece
                raw_pos += this_run
                continue
            # ---- verbatim / aligned block: hot loop ----
            mmax, msyms, mlns = self.main
            lmax, lsyms, llns = self.length
            amax, asyms, alns = self.aligned
            is_aligned = self.block_type == 2
            buf, left, wp = bits.buf, bits.left, bits.wp
            while this_run > 0:
                while left < mmax:
                    buf = ((buf & masks[left]) << 16) | words[wp]
                    wp += 1
                    left += 16
                idx = (buf >> (left - mmax)) & masks[mmax]
                left -= mlns[idx]
                sym = msyms[idx]
                if sym < 256:
                    out.append(sym)
                    this_run -= 1
                    continue
                sym -= 256
                mlen = sym & 7
                if mlen == 7:
                    if lsyms is None:
                        raise LzxError("length tree used but empty")
                    while left < lmax:
                        buf = ((buf & masks[left]) << 16) | words[wp]
                        wp += 1
                        left += 16
                    idx = (buf >> (left - lmax)) & masks[lmax]
                    left -= llns[idx]
                    mlen += lsyms[idx]
                mlen += 2
                slot = sym >> 3
                if slot == 0:
                    off = R0
                elif slot == 1:
                    off = R1
                    R1 = R0
                    R0 = off
                elif slot == 2:
                    off = R2
                    R2 = R0
                    R0 = off
                else:
                    extra = 17 if slot >= 36 else EXTRA_BITS[slot]
                    off = POSITION_BASE[slot] - 2
                    if is_aligned and extra >= 3:
                        if extra > 3:
                            k = extra - 3
                            while left < k:
                                buf = ((buf & masks[left]) << 16) | words[wp]
                                wp += 1
                                left += 16
                            left -= k
                            off += ((buf >> left) & masks[k]) << 3
                        while left < amax:
                            buf = ((buf & masks[left]) << 16) | words[wp]
                            wp += 1
                            left += 16
                        idx = (buf >> (left - amax)) & masks[amax]
                        left -= alns[idx]
                        off += asyms[idx]
                    elif extra > 0:
                        while left < extra:
                            buf = ((buf & masks[left]) << 16) | words[wp]
                            wp += 1
                            left += 16
                        left -= extra
                        off += (buf >> left) & masks[extra]
                    else:
                        off = 1
                    R2 = R1
                    R1 = R0
                    R0 = off
                src = len(out) - off
                if src < 0:
                    raise LzxError("match offset before the start of the output")
                if off >= mlen:
                    out += out[src:src + mlen]
                else:  # overlapping copy repeats the last `off` bytes
                    out += (out[src:] * (mlen // off + 1))[:mlen]
                this_run -= mlen
            bits.buf, bits.left, bits.wp = buf, left, wp
            if this_run < 0:  # a match ran past the block boundary into the next run
                over = -this_run
                if over > self.block_remaining:
                    raise LzxError("match overran the block")
                self.block_remaining -= over
                todo -= over
        self.R = [R0, R1, R2]
        if len(out) - frame_start != frame_size:
            raise LzxError(f"frame decoded to {len(out) - frame_start} bytes, expected {frame_size}")
        if self.intel_filesize:
            _e8(out, frame_start, len(out), self.intel_filesize)


def _e8(out, start, end, filesize):
    i = start
    stop = end - 10
    while i < stop:
        if out[i] == 0xE8:
            cur = i
            absv = struct.unpack_from("<i", out, i + 1)[0]
            if -cur <= absv < filesize:
                rel = absv - cur if absv >= 0 else absv + filesize
                struct.pack_into("<i", out, i + 1, rel)
            i += 5
        else:
            i += 1


def decompress_xnb(data: bytes, out_len: int) -> bytes:
    """Decompress an XNB LZX payload (everything after the 14-byte compressed header)."""
    dec = LzxDecoder(16)
    pos = 0
    n = len(data)
    while pos + 1 < n and len(dec.out) < out_len:
        hi = data[pos]
        lo = data[pos + 1]
        if hi == 0xFF:
            frame_size = (lo << 8) | data[pos + 2]
            block_size = (data[pos + 3] << 8) | data[pos + 4]
            pos += 5
        else:
            frame_size = FRAME_SIZE
            block_size = (hi << 8) | lo
            pos += 2
        if block_size == 0 or frame_size == 0:
            break
        dec.frame(data[pos:pos + block_size], frame_size)
        pos += block_size
    if len(dec.out) != out_len:
        raise LzxError(f"decompressed {len(dec.out)} bytes, header says {out_len}")
    return bytes(dec.out)
