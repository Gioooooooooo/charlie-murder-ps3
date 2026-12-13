# Content converter (`content/`)

Technical description of every format and algorithm in the Xbox 360 content converter, as
implemented. Module and function names refer to the code in `content/`; the command-line
driver is `tools/convert_content.py`, the tests are in `tests/content/`
(`python -m unittest discover -s tests/content -v`). No game data is stored in the repository;
the tools read the user's own extracted package and write to a folder outside it.

Contents: [XNB](#1-xnb-container) · [LZX](#2-lzx-decompression) · [Texture2D](#3-texture2d) ·
[Xenos tiling and swaps](#4-xenos-endian-swaps-and-tiling) · [DXT](#5-pixel-decoding) ·
[RSX output](#6-rsx-output-rsxt) · [Verification](#7-verification-against-the-pc-build) ·
[SpriteFont](#8-spritefont) · [Effects](#9-effects) · [Xenos microcode](#10-xenos-microcode-disassembler) ·
[XACT](#11-xact-audio) · [CLI](#12-cli) · [Results](#13-results) · [Open items](#14-open-items)

## 1. XNB container

`xnb.py: parse_header, read_xnb`

| Offset | Type | Field |
| --- | --- | --- |
| 0 | char[3] | `"XNB"` |
| 3 | char | platform: `w` Windows, `x` Xbox 360, `m` Windows Phone |
| 4 | u8 | format version (5 = XNA 4.0; others rejected) |
| 5 | u8 | flags: `0x01` HiDef (`FLAG_HIDEF`), `0x80` LZX (`FLAG_LZX`), `0x40` LZ4 (MonoGame, rejected) |
| 6 | u32 LE | total file size (checked against the real size) |
| 10 | u32 LE | decompressed payload size, only when `flags & 0x80` |
| 10 / 14 | | payload, LZX-framed when compressed |

Payload (`read_xnb`, `ContentContext`): 7-bit encoded reader count (`BinReader.int7`, the
`BinaryReader.Read7BitEncodedInt` encoding), then per reader a string (7-bit length + UTF-8) and
an `i32` version; a 7-bit shared resource count; then the primary object and the shared
resources, each written as a 7-bit type id (0 = null, else 1-based index into the reader table)
followed by the reader's data (`ContentContext.read_object`).

Byte order on the 360: the header, the reader table and every primitive written by the
standard type writers are little-endian, as on the PC (`BinReader` is little-endian). Only
the opaque GPU blobs are big-endian: Texture2D level data and effect bytecode.

Readers implemented (`xnb.READERS`, registered with `@type_reader`): `Texture2DReader`
(`texture.read_texture2d`), `SpriteFontReader` (`spritefont.read_spritefont`),
`EffectReader` (`effect.read_effect`), `ListReader\`1` (value-type elements read inline via
`VALUE_TYPES`: Rectangle, Vector2, Vector3, Char, Int32, Single, Boolean; others via
`read_object`), `RectangleReader`, `Vector3Reader`, `CharReader`, `Int32Reader`,
`StringReader`. `short_type_name` strips assembly qualifications from (generic) type names;
`TypeReaderInfo.base` is the reader class name used for dispatch.

The game's 502 XNBs use 9 reader types; 501 are LZX-compressed (flags `0x81`), `gfx/1x1.xnb`
is not (flags `0x01`). Every file is read to the last payload byte (checked by the CLI as
`fully_consumed`).

## 2. LZX decompression

`lzx.py: decompress_xnb, LzxDecoder` (adapted, as its header says, from the author's own
GugaView decoder, which follows libmspack's `lzxd`).

XNB framing (XMemCompress), read by `decompress_xnb`; note these two fields are big-endian:

    hi = u8, lo = u8
    hi == 0xFF: frame_size = lo << 8 | u8, block_size = u16 BE   (5-byte header)
    else:       frame_size = 0x8000,       block_size = hi << 8 | lo  (2-byte header)
    then block_size bytes of LZX bitstream that decode to frame_size bytes

LZX parameters: window 2^16 (`LzxDecoder(16)`, 32 position slots, main tree
256 + 32*8 = 512 symbols), length tree 249 symbols, aligned tree 8 symbols. Bit reader
(`_Bits`): the chunk is read as 16-bit little-endian words consumed MSB-first; the bit buffer
restarts at every chunk while the LZX state (trees, R0-R2, current block and its remaining
length) carries over across chunks. The whole output is kept and serves as the window.

Per frame (`LzxDecoder.frame`): on the very first frame a 1-bit flag announces an Intel E8
translation header (32-bit file size; post-processed by `_e8`). Blocks: 3-bit type, 24-bit
size (16 + 8 bits). Verbatim (1) and aligned (2) blocks read pre-tree-coded length tables
(`_read_lengths`, codes 17/18/19 = zero runs of 4+4 bits / 20+5 bits / same-run of 4+1 bits)
for main elements 0-255 and 256-end, then the length tree; aligned blocks first read eight
3-bit aligned-tree lengths. Canonical Huffman tables (`_build_table`) are flat lookup arrays
indexed by the next `maxlen` bits. Matches: `slot = (sym-256) >> 3`, length header
`(sym-256) & 7` (7 = add a length-tree symbol), length + 2; slots 0-2 are the repeated offsets
R0/R1/R2 (with the LRU swap); slot >= 3 reads `EXTRA_BITS[slot]` (17 for slot >= 36) verbatim
bits, or in aligned blocks `extra-3` verbatim bits << 3 plus an aligned-tree symbol, added
to `POSITION_BASE[slot] - 2`. Uncompressed (3) blocks align the stream to 16 bits (1-16
bits dropped, never 0), read R0-R2 as raw u32 LE, copy bytes, and re-align on an odd length.
A match may run past the block boundary; the overrun is charged to the next block.

Tested on a synthetic uncompressed-block stream (`tests/content/test_xnb_lzx.py`) and on all
502 game files (`CM360_FULL=1`).

## 3. Texture2D

`texture.py: read_texture2d, Texture2D, xbox_to_pc, level_size, FORMAT_LAYOUT`

Texture2DReader data (little-endian header): `i32 SurfaceFormat`, `u32 width`, `u32 height`,
`u32 level count`, then per level `u32 byte size` + bytes. `Texture2D.level_dims(i)` is
`(max(1, w >> i), max(1, h >> i))`; `level_size` is
`ceil(w/bw) * ceil(h/bw) * bytes_per_block` with `FORMAT_LAYOUT[fmt] = (bw, bytes, swap)`.

On the 360 the level bytes are the **linear** image in the GPU's big-endian element order.
`Texture2D.pc_level(i, tiled=False)` calls `xbox_to_pc(fmt, w, h, data, tiled)`:

1. if `tiled`: `xenos.untile` with element = texel or 4x4 block, dimensions in elements;
2. `xenos.endian_swap(data, FORMAT_LAYOUT[fmt][2])`: `8in16` for DXT1/3/5 and all 16-bit
   formats, `8in32` for Color and other 32-bit-element formats, none for Alpha8.

The result is the PC (D3D9) byte layout: DXT blocks as on the PC, Color as R,G,B,A bytes.

Formats in this game: Dxt5 457 textures, Dxt1 25, Dxt3 2 (the two SpriteFont textures),
Color 3. Three textures have mip chains (`gfx/attribs` 11 levels, `gfx/text` 11,
`gfx/sprites` 12); all others have one level. Every level of all 487 textures has exactly
`level_size` bytes, i.e. the unpadded linear size (a tiled surface would be padded to 32x32
elements; see the negative control in section 7).

## 4. Xenos endian swaps and tiling

`xenos.py`

Swaps (Xenia's `xenos::Endian`): `swap8in16` (AB CD -> BA DC), `swap8in32` (ABCD -> DCBA),
`swap16in32` (ABCD -> CDAB); `endian_swap(data, mode)` selects by name.

Tiled 2D addressing, `tiled_offset_2d(x, y, width, texel_pitch)` (the XDK's
`XGAddress2DTiledOffset`), returning an element index; `width` in elements, padded to 32:

    aligned_width = (width + 31) & ~31
    log_bpp = (pitch >> 2) + ((pitch >> 1) >> (pitch >> 2))      # 1,2,4,8,16 -> 0..4
    macro  = ((x >> 5) + (y >> 5) * (aligned_width >> 5)) << (log_bpp + 7)
    micro  = ((x & 7) + ((y & 6) << 2)) << log_bpp
    offset = macro + ((micro & ~15) << 1) + (micro & 15)
             + ((y & 8) << (3 + log_bpp)) + ((y & 1) << 4)
    index  = (((offset & ~511) << 3) + ((offset & 448) << 2) + (offset & 63)
              + ((y & 16) << 7) + (((((y & 8) >> 2) + (x >> 3)) & 3) << 6)) >> log_bpp

`tiled_offset_2d_xenia(x, y, pitch, log_bpp)` is the same function in the two-part form of
Xenia's `texture_address.h` (row-dependent "outer" + column-dependent "inner" part, byte
offset); the tests check that both agree for pitches 1-16 and several widths, and that the
offsets of a 64x64 surface are a permutation. `tiled_size` = aligned width x aligned height x
pitch; `untile` / `tile` move whole elements (round trip tested). The game's XNBs do not need
untiling (section 3), so the tiled path is exercised by tests and the `tiled=True` option.

## 5. Pixel decoding

`texture.py: decode_block, decode_dxt, decode_rgba, _palette, _alpha_codes`

Input is PC byte order; output RGBA8 with alpha as stored (XNA content is premultiplied).

* DXT colour: `c0, c1, indices = <HHI`; 565 -> 888 by bit replication (`_E5[v] = v<<3 | v>>2`,
  `_E6[v] = v<<2 | v>>4`). 4-colour mode (`c0 > c1`, and always for DXT3/5):
  `c2 = floor(c0*(1-1/3) + c1*(1/3))`, `c3 = floor(c0*(1-2/3) + c1*(2/3))` in doubles;
  DXT1 3-colour mode (`c0 <= c1`): `c2 = floor((c0+c1)*0.5)`, `c3` = transparent black.
  Index of texel i = `(indices >> 2i) & 3`, row-major in the 4x4 block.
* DXT3 alpha: 8 bytes, texel `2k` = low nibble of byte k, `2k+1` = high nibble, expanded `n*17`.
* DXT5 alpha: `a0, a1`, 48-bit LE index field, 3 bits per texel; `a0 > a1`: 8 codes
  `floor(((7-i)*a0 + i*a1)/7)`; else 6 interpolated `floor(((5-i)*a0 + i*a1)/5)` plus 0, 255.
* 16-bit formats: Bgr565, Bgra5551, Bgra4444 (`_decode_16`); Alpha8 -> (255,255,255,a);
  Color is copied.

This rounding is that of the PC oracle's decoder (xnb.js, a libsquish port), so that a correct
decode matches the oracle byte for byte; it is a reference decode, not a model of GPU
filtering. `decode_dxt` decodes each distinct block once (cache keyed by block bytes).

## 6. RSX output (.rsxt)

`rsx.py: build, swizzle_index, swizzle, unswizzle, element_convert, RsxTexture.to_bytes, parse, to_pc_levels`

GCM formats (`GCM_FORMATS`, values of `CELL_GCM_TEXTURE_*`):

| XNA SurfaceFormat | GCM | Element bytes in RSX memory |
| --- | --- | --- |
| Color (0) | `A8R8G8B8` 0x85 | A, R, G, B (`rgba_to_argb` from the PC's R, G, B, A) |
| Bgr565 (1) | `R5G6B5` 0x84 | 16-bit word big-endian (`_swap16`) |
| Bgra5551 (2) | `A1R5G5B5` 0x82 | 16-bit word big-endian |
| Bgra4444 (3) | `A4R4G4B4` 0x83 | 16-bit word big-endian |
| Dxt1 (4) | `COMPRESSED_DXT1` 0x86 | blocks unchanged from D3D9 |
| Dxt3 (5) | `COMPRESSED_DXT23` 0x87 | blocks unchanged |
| Dxt5 (6) | `COMPRESSED_DXT45` 0x88 | blocks unchanged |
| Alpha8 (12) | `B8` 0x81 | byte, with remap `REMAP_ALPHA8` |

`CELL_GCM_TEXTURE_LN` (0x20) is OR-ed into the format byte for linear data; `UN` (0x40) is
never set. Remap word: `REMAP_IDENTITY = 2<<14 | 2<<12 | 2<<10 | 2<<8 | B<<6 | G<<4 | R<<2 | A`
with `FROM_A=0, FROM_R=1, FROM_G=2, FROM_B=3, REMAP=2` = `0xAAE4`.

Layout (`build(xna_format, w, h, pc_levels, layout='auto')`):

* swizzled, chosen by `auto` for uncompressed power-of-two textures: element index
  `swizzle_index(x, y, w, h)` interleaves the bits of x and y starting with x at bit 0
  (x0 y0 x1 y1 ...) while both coordinates have bits left (`log2 w`, `log2 h`), then the
  remaining bits of the larger dimension in order; computed as `xs[x] | ys[y]` from two
  tables. Each mip level is swizzled on its own, levels packed back to back, pitch 0.
* linear otherwise (always for DXT): rows of `pitch = ceil(w/bw) * bytes` (level 0), each
  smaller level padded to that pitch (one pitch register for the whole chain).

These rules are RSX behaviour as implemented by RPCS3; they have not yet been checked on real
hardware. Header (`HEADER = >4sHHBBBBHHIIII`, 32 bytes, big-endian for the PPU):

| Offset | Type | Field |
| --- | --- | --- |
| 0 | char[4] | `RSXT` |
| 4 | u16 | version 1 |
| 6 | u16 | header size 32 |
| 8 | u8 | GCM format incl. `LN` |
| 9 | u8 | mip level count |
| 10 | u8 | dimension (2) |
| 11 | u8 | flags: bit 0 swizzled, bit 1 premultiplied alpha |
| 12 | u16, u16 | width, height |
| 16 | u32 | pitch (0 when swizzled) |
| 20 | u32 | remap |
| 24 | u32 | data size |
| 28 | u32 | source XNA SurfaceFormat |
| 32 | | level 0, level 1, ... |

`to_pc_levels(parse(blob))` inverts the conversion and is used to check every output.
In this game: 484 DXT textures linear (`0xA6/0xA7/0xA8`), 2 Color textures swizzled (`0x85`),
1 non-power-of-two Color texture linear (`0xA5`).

## 7. Verification against the PC build

`oracle.py: xnbjs_view, texture_oracle_rgba, compare_rgba, load_png_rgba, oracle_json`

The oracle is a private export of the Steam PC build made with xnb.js: one PNG per texture
(level 0) and one JSON per XNB. xnb.js writes un-premultiplied pixels:
`inv = 255/a; c' = min(ceil(c*inv), 255)` (a = 0: c' = 0 if c = 0 else 255).
`texture_oracle_rgba` decodes our level 0 with that per-block transform (DXT) or per pixel
(`xnbjs_view`); `compare_rgba` reports exact equality or differing-pixel counts and errors.
The CLI's `--verify` additionally checks that each `.rsxt` converts back to the PC-order
bytes of every level (`rsx_roundtrip`).

Negative controls (`test_texture.OracleTextures.test_negative_controls`, on `gfx/icons`, a
256x256 Color texture whose tiled and linear sizes are equal): without the endian swap, or
read as Xenos-tiled, the 360 data does not match the PC pixels. On `gfx/scenes/tommy`
(Dxt5) and `gfx/upsell/upsell1` (Dxt1) only the 8-in-16 swap matches; on `gfx/icons` only
8-in-32.

## 8. SpriteFont

`spritefont.py: read_spritefont, SpriteFont.to_json`

After the SpriteFontReader type id (all little-endian; only the texture's pixels are
big-endian): `object Texture2D`, `object List<Rectangle> glyphs` (u32 count + count x 4 i32
`x, y, width, height`), `object List<Rectangle> cropping`, `object List<char> characters`
(u32 count + UTF-8 chars, `BinReader.char`), `i32 line spacing`, `f32 spacing`,
`object List<Vector3> kerning` (u32 count + 3 f32: left bearing, width, right bearing),
`bool has default character` + UTF-8 char. `to_json` uses the oracle's key names
(`glyphs, cropping, characterMap, verticalLineSpacing, horizontalSpacing, kerning,
defaultCharacter`). The CLI writes `<name>.font.json` and the texture as `<name>.rsxt`.

## 9. Effects

`effect.py: parse_effect, parse_shader_container, parse_ctab`

EffectReader data: `u32 size` + effect bytes. The 360 effect is big-endian; the same parser
reads the PC `.cso` (little-endian), chosen by the byte order of the `0xBCF00BCF` signature.

| Offset | Field |
| --- | --- |
| 0x00 | `0xBCF00BCF` (`EFFECT_MAGIC`) |
| 0x04 | header size (0x10) = offset of the D3D effect |
| 0x10 | `0xFEFF0901` (`FX_TAG`, fx_2_0) |
| 0x14 | offset of the effect body, relative to BASE = header + 8 |

Body at BASE + offset (field names as in Wine's d3dx9 `effect.c`):
`parameter_count, technique_count, (unknown), object_count`; parameters
(`typedef offset, value offset, flags, annotation_count`, annotations as typedef/value offset
pairs); techniques (`name offset, annotation_count, pass_count`, annotations, passes); passes
(`name offset, annotation_count, state_count`, annotations, states); states
(`operation, index, typedef offset, value offset`); then `string_count, resource_count`;
strings (`object id, size, bytes` padded to 4); resources
(`technique_index, index, element_index, state_index, usage, size, bytes` padded to 4).
A resource with `technique_index != 0xFFFFFFFF` attaches to
`techniques[ti].passes[index].states[state_index]`, otherwise to a sampler state of
`parameters[index]` (element `element_index`).

Typedef (`_parse_typedef`): `type, class, name offset, semantic offset, element_count`, then
`columns, rows` for scalar/vector/matrix classes or `member_count` + inline member typedefs
for structs. Values (`_parse_value`): floats/ints/bools read as arrays of
`rows*columns*max(1, elements)`; samplers as `state_count` + states; other objects as object
ids. Names are `u32 length` (incl. NUL) + bytes, relative to BASE.

State operations differ between the compilers (pixel shader: 0x93 on the PC, 0x5D on the
360 for all 15 effects), so `Pass.shaders()` finds shaders by the typedef type
(`D3DXPT_PIXELSHADER` 15 / `D3DXPT_VERTEXSHADER` 16).

The game has 15 effects on the 360 (`agua, bloom, bloomtint, burst, burstblast, floor,
main, main.old, motionblur, solid, thresh, tint, toast, tshirt, worldmap`); the PC build has
18 (`bloom/BloomCombine, BloomExtract, GaussianBlur` exist only there). Each has one technique
with one pass `P0` holding one pixel shader; there are no vertex shaders (XNA's SpriteBatch
vertex shader is used).

### Xenos shader container

Big-endian u32s (`parse_shader_container`); field names are ours, meanings established on
these 15 shaders:

| Offset | Field | Meaning |
| --- | --- | --- |
| 0x00 | magic | `0x102A1100` (`SHADER_MAGIC`); low byte 0 for all 15 (pixel) shaders |
| 0x04 | virtual_size | header and tables |
| 0x08 | physical_size | data after the virtual part; virtual + physical = blob size |
| 0x0C | | 0 |
| 0x10 | ctab_offset | `u32 size` then a `D3DXSHADER_CONSTANTTABLE` (Size, Creator, Version, Constants, ConstantInfo, Flags, Target; offsets relative to it; 20-byte `D3DXSHADER_CONSTANTINFO` entries: Name, RegisterSet u16, RegisterIndex u16, RegisterCount u16, Reserved u16, TypeInfo, DefaultValue) - Version `0xFFFF0300`, Target `ps_3_0`, Creator `2.0.11626.0` |
| 0x14 | defs_offset | 0, or the literal-constant definition table (up to info_offset) |
| 0x18 | info_offset | program info: `info[0]` = microcode offset in the physical part, `info[1]` = microcode size, `info[2..]` not interpreted |
| 0x1C, 0x20 | | 0 |

Physical part: `[0, info[0])` is the literal constant image (16 bytes per float4 register),
`[info[0], info[0]+info[1])` the microcode. The literal image ends at `c255`
(`XenosShader.literal_base = 256 - len/16`, `literal_registers()`). This mapping was verified
by matching literal values against the PC build's `def` constants (agua: `c251..c255` hold
`6.28319, 0.159155, -3.14159` / `0.003, 0.25, 1, 0.5` / `7.2, 1.3, ...` exactly where the PC
code uses them; also burst, bloom, motionblur, thresh), and it agrees on all 13 shaders that
have a definition table with the table's float range: `u16 first register` in the 512-entry
shared constant file (pixel constants at 256 + n) and `u16 dword count`
(`XenosShader.float_literal_range`; agua `0x01F8, 0x0020` = c248, 8 registers). Tables with an
integer part (burst, burstblast, motionblur) contain `0x239C0001` and a value (7, 7, 6) that
matches the loop count the PC build unrolls; this is recorded, not decoded.

## 10. Xenos microcode disassembler

`ucode.py: disassemble, disassemble_bytes, split_cf_slot, parse_cf, CfInstr.text, AluInstr, disasm_alu, FetchInstr, disasm_fetch, alu_swizzle`

Reference: Xenia `src/xenia/gpu/ucode.h` (BSD), cross-checked with Mesa freedreno
`instr-a2xx.h` (MIT); the bit layouts below are implemented independently in Python (no code
copied); opcode names follow Xenia. Microcode is big-endian u32s grouped in 96-bit slots.

Control flow. The program starts with CF slots, two 48-bit instructions each
(`split_cf_slot`): `A = d0 | (d1 & 0xFFFF) << 32`, `B = (d1 >> 16) | d2 << 16`; opcode =
bits 44-47, address mode = bit 43. Opcodes: 0 nop, 1 exec, 2 exece, 3 cexec, 4 cexece,
5 cexec_pred, 6 cexece_pred, 7 loop, 8 endloop, 9 ccall, 10 ret, 11 cjmp, 12 alloc,
13 cexec_pred_clean, 14 cexece_pred_clean, 15 vfetch_end.

* exec family: `address` bits 0-11 (slot index from the start of the microcode), `count`
  12-14, `is_yield` 15, `sequence` 16-27 (2 bits per instruction: bit 0 = fetch,
  bit 1 = serialize), vertex cache bits 28-33; `is_predicate_clean` bit 41;
  cexec: `bool_address` bits 34-41, `condition` bit 42; cexec_pred: `condition` bit 42.
* loop/endloop: address bits 0-12 = a CF instruction index (`exit=` / `body=`), loop
  constant id bits 16-20, loop repeat bit 13; ccall/cjmp: address 0-12, unconditional 13,
  predicated 14, `bool_address` 34-41, condition 42.
* alloc: size bits 0-2, `alloc_type` bits 41-42 (1 position, 2 interpolators / colors in a
  pixel shader, 3 memory).

The CF list ends at the first exec-end type instruction; instruction slots start at the
lowest exec address.

ALU instruction (`AluInstr`), words w0 w1 w2:

| Word | Bits | Field |
| --- | --- | --- |
| w0 | 0-5, 6, 7 | vector_dest, vector_dest_rel, abs_constants |
| w0 | 8-13, 14, 15 | scalar_dest, scalar_dest_rel, export_data |
| w0 | 16-19, 20-23 | vector_write_mask, scalar_write_mask |
| w0 | 24, 25, 26-31 | vector_clamp, scalar_clamp, scalar_opc |
| w1 | 0-7, 8-15, 16-23 | src3_swiz, src2_swiz, src1_swiz |
| w1 | 24, 25, 26 | src3/src2/src1 negate |
| w1 | 27, 28, 29, 30, 31 | pred_condition, is_predicated, address_absolute, const_1_rel_abs, const_0_rel_abs |
| w2 | 0-7, 8-15, 16-23 | src3_reg, src2_reg, src1_reg |
| w2 | 24-28 | vector_opc |
| w2 | 29, 30, 31 | src3_sel, src2_sel, src1_sel (1 = temporary register, 0 = float constant) |

Temporary operand: `r(reg & 0x3F)`, bit 6 relative (`+aL`), bit 7 absolute value; constant
operand: `c(reg)`, absolute value from `abs_constants`, relative addressing from
`const_0_rel_abs` / `const_1_rel_abs` (first/second constant operand) and
`address_absolute` (`a0` vs `aL`). Swizzles are relative: component i reads
`((swiz >> 2i) + i) & 3` (`alu_swizzle`; 0 = `.xyzw`, 0x6C = `.xxxx`, 0x1B = `.wwww`).
The vector op reads src1, src2, src3 by its operand count (`VECTOR_OPS`: 0 add ... 29 maxa);
the scalar op reads src3 (`SCALAR_OPS`: 0 adds ... 50 retain_prev). For `mulsc*/addsc*/subsc*`
the second register is `(opc & 1) | (src3_swiz & 0x3C) | (src3_sel << 1)`, component
`src3_swiz & 3`, and the constant component `((src3_swiz >> 6) + 3) & 3` (Xenia's formulas).
Exports: with `export_data`, both ops write the export register named by `vector_dest`
(pixel shader: 0-3 `oC0-3`, 61 `oDepth`; vertex: 62 `oPos`, 63 `oPts`, 0-15 interpolators);
a component set in both masks receives the constant 1.0 (Xenia's `GetConstant1WriteMask`).
This is confirmed by the PC code where it occurs: agua, burst, motionblur end with
`oC0.xyz` from the vector op and `oC0.w = 1.0`, matching `mov r.w, 1.0` on the PC.

Not settled: which swizzled components a scalar op reads. Every operand of a one- or
two-operand scalar op in the game's code has all four swizzle components equal, so the disassembler prints that one
component and would flag a mixed swizzle (`Disassembly.unknown`; none occur).

Fetch (`disasm_fetch`), opcode = w0 bits 0-4 (0 vfetch, 1 tfetch, 16-26 texture get/set ops):

* tfetch: w0 `src_reg` 5-10, `src_reg_am` 11, `dst_reg` 12-17, `dst_reg_am` 18,
  `fetch_valid_only` 19, `const_index` 20-24 (`tf#`), `tx_coord_denorm` 25, `src_swiz` 26-31
  (3 x 2 bits, absolute); w1 `dst_swiz` 0-11 (4 x 3 bits: 0-3 xyzw, 4 = 0, 5 = 1, 7 = keep),
  `mag/min/mip_filter` 12-17, `aniso_filter` 18-20, `arbitrary_filter` 21-23, volume filters
  24-27, `use_comp_lod` 28, `use_reg_lod` 29, `pred_select` 31; w2 `use_reg_gradients` 0,
  `sample_location` 1, `lod_bias` 2-8 (signed /16), `dimension` 14-15 (1D/2D/3D/Cube),
  `offset_x/y/z` 16-20/21-25/26-30 (signed /2), `pred_condition` 31.
* vfetch: as Xenia's `VertexFetchInstruction` (const index 20-24 x 3 + `const_index_sel`
  25-26, `src_swiz` 30-31, `data_format` w1 16-21, `stride` w2 0-7, `offset` w2 8-30); not
  used by this game.

Output example (a hand-built program from `tests/content/test_effect.py`):

      cf0   exec addr=2 cnt=1
           2  tfetch2D r0.xyzw, r0.xy, tf0
      cf1   alloc colors size=0
      cf2   exece addr=3 cnt=2
           3  add oC0.x___, r0.x, c0.x
           4  mad oC0._yz_, r0, c1.x, c2.w    ; oC0.___w = 1.0
              + maxs oC0.x___, c2.w

All 15 shaders disassemble with nothing unknown: 213 ALU and 37 fetch instructions in total.
Opcodes that occur: vector add, mul, mad, max, min, sgt, sge, cndeq, cndgt, dp2add, dp3,
frc, setp_gt_push, setp_ne_push; scalar maxs, adds, adds_prev, muls_prev, mulsc0, addsc0,
addsc1, subsc0, subsc1, rcp, sin, cos, sgts, setp_gt, setp_ne, setp_inv, setp_pop,
retain_prev; CF exec, exece, alloc, loop, endloop, cjmp, cexec_pred, cexec_pred_clean.
The tool writes a listing per effect (`<name>.fx.txt`) with the CTAB constants and the
non-zero literal registers.

## 11. XACT audio

`xact.py: read_wavebank, read_wavebank_header, read_soundbank, MiniWaveFormat, read_global_settings_header`

Byte order from the signature: 360 banks read `DNBW` / `KBDS` / `FSGX` as bytes (big-endian),
PC banks `WBND` / `SDBK` / `XGSF`.

Wave bank (`xact3wb.h` names): `dwSignature, dwVersion (46), dwHeaderVersion (44),
Segments[5] {dwOffset, dwLength}` = BANKDATA, ENTRYMETADATA, SEEKTABLES, ENTRYNAMES,
ENTRYWAVEDATA. BANKDATA: `dwFlags` (0x1 streaming, 0x10000 entry names, 0x20000 compact,
0x40000 sync disabled, 0x80000 seek tables), `dwEntryCount`, `szBankName[64]`,
`dwEntryMetaDataElementSize` (24), `dwEntryNameElementSize` (64), `dwAlignment`,
`CompactFormat`, `BuildTime` (u64). Entry: `dwFlagsAndDuration` (flags bits 0-3, duration in
samples bits 4-31), `Format`, `PlayRegion {dwOffset (relative to segment 4), dwLength}`,
`LoopRegion {dwStartSample, dwTotalSamples}`. `MINIWAVEFORMAT` bit fields from bit 0:
`wFormatTag:2` (0 PCM, 1 XMA, 2 ADPCM, 3 WMA), `nChannels:3`, `nSamplesPerSec:18`,
`wBlockAlign:8`, `wBitsPerSample:1`. On the 360 the u32s are stored big-endian with the same
bit positions in the value (every entry then decodes to XMA with 1-2 channels, and the last
entry's data ends exactly at the end of each file). Compact banks are
rejected (none here). `read_wavebank_header` reads only up to the end of the first four
segments, so the 208 MB music bank is not loaded.

Sound bank (layout as read by MonoGame's `SoundBank`; one correction found here: the cue
name table length is the u16 at offset 32, after an unknown u16 at 30, which makes
`cue names offset + length` equal the file size in all four banks): signature, tool version
(46), format version (43), crc, last-modified time, platform (3), simple/complex/total cue
counts, wave bank count, sound count, cue name table length, ten u32 offsets (simple cues,
complex cues, cue names, -, variation tables, -, wave bank names, cue name hash table, cue
name hash values, sounds), bank name[64]. Cue names come from the hash-values table
(`{u32 name offset, u16}` per cue, simple cues first). Simple cue: `{u8 flags, u32 sound
offset}`; complex cue (15 bytes): `u8 flags`, then `u32 sound offset, u32` when `flags & 4`
or `u32 variation table offset, u32 transition table offset`, then instance limit, fade
in/out, instance flags. Sound: `u8 flags (bit 0 complex), u16 category, u8 volume,
i16 pitch, u8 priority, u16 entry length`, then for simple sounds `u16 track` (wave index)
and `u8 wave bank index`. Complex sounds (clips/events) and variation tables are not decoded.
`.xgs`: only signature and versions.

| Bank | Flags | Entries | Codec | Cues (simple / complex) |
| --- | --- | --- | --- | --- |
| fx | 0x80000 | 187 | XMA 187 | 170 (150 / 20) |
| music | 0x80001 (streaming) | 48 | XMA 48 | 48 (48 / 0) |
| track | 0x80000 | 18 | XMA 18 | 18 (18 / 0) |
| vox | 0x80000 | 402 | XMA 402 | 264 (89 / 175) |

Stored `nSamplesPerSec` values, reported as stored: track 44100 for all 18 entries; music
44099-44100 (18 of 48 entries at 44099); fx 10931-47975 Hz (119 distinct values, 21 of 187
entries exactly 44100); vox 43555-44402 Hz (167 distinct values, 97 of 402 exactly 44100).
Many sit slightly off the standard rates; what that means for XMA playback is not verified
(no XMA decoding yet). Every 360 cue name appears in the
list of names scraped from the PC build's `.xsb` files (`reports/audio_cue_candidates.csv` of
the private research folder).

## 12. CLI

    python tools/convert_content.py --game <Content> --out <dir> [--oracle <dir>] [--verify]
        [--png] [--layout auto|linear|swizzle] [--only SUBSTR] [--jobs N] [--no-audio]

Writes `<name>.rsxt` (textures, font textures), `<name>.font.json`, `<name>.fx.txt` +
`<name>.fx.json`, `sfx/<bank>.bank.json`, and `_report.json` with per-file results and
totals. Runs in parallel processes (`--jobs`, default CPU count - 1).

## 13. Results

Full run on the retail package (`--verify`, 10 jobs, 174 s):

* XNB: 502/502 read without error, 502/502 payloads consumed to the last byte.
* Textures (487 incl. the 2 font textures): 487/487 `.rsxt` round trips byte-exact (all
  levels). Against the PC oracle: 487 compared, **482 pixel-exact** (686,367,377 pixels
  compared in total over the 485 same-size textures; 7,189,147 differ, all in the three
  textures below). The 5 others:
  * `SpriteFont1_JPN` (4096x3768 Dxt3): the oracle PNG is garbled - at the glyph
    rectangles (which match the PC metrics exactly) our decode shows the expected glyphs
    while the oracle shows column-scrambled shapes; both images have the same pixel counts
    for the four most frequent alpha values (0, 255, 85, 170). Treated as an oracle defect (7,151,020 differing pixels).
  * `gfx/attribs` (360 1152x1408, PC 1152x1792) and `gfx/text` (360 1024x1728, PC
    1024x1856): the PC sheets are taller; in the common area 57,000 and 4,612 pixels differ.
  * `gfx/shipin` (2048x2048): 1,966 pixels in 132 of 262,144 blocks, one small area, alpha
    identical - a local art difference.
  * `gfx/scenes/standrex` (512x480): 36,161 pixels in 2,490 of 15,360 blocks, colour only
    (929 alpha differences) - the art differs.
  These are attributed to content differences between the builds, not to the decoder,
  which is exact on the other 482 (including all three formats and the swizzled path).
* SpriteFont: 2/2 metric sets identical to the PC build (glyphs, cropping, characters,
  spacing, kerning, default character); Arial's texture pixel-exact.
* Effects: 15/15 parsed (techniques, passes, CTAB, literals) and disassembled.
* XACT: 4/4 wave banks and sound banks parsed (table above).

## 14. Open items

* Effect translation to RSX (NV40) fragment programs is not started; the disassembly,
  constant/literal maps and the PC `ps_2_0` code are the inputs for it.
* XMA decoding (all 655 wave entries are XMA) is not implemented.
* Complex sounds, variation tables and `.xgs` categories/variables are not decoded.
* RSX layout rules (swizzle order, shared pitch for linear mip chains, pitch alignment) follow
  RPCS3 and need a check on hardware.
* Which components a scalar ALU op reads from a mixed swizzle is not established (does not
  occur in this game).
