# cmgfx: the RSX 2D graphics backend

`cmgfx` is the native graphics layer under the port's XNA 4.0 replacement: `SpriteBatch`,
`Texture2D`, `RenderTarget2D`, `GraphicsDevice` and `Effect` call it through cil2c internal
calls. It draws through PSL1GHT's `librsx`/`libgcm_sys` on the PS3 (`xna/native/rsx/`), and
there is a second implementation of the same header on Win32 + OpenGL (`xna/native/pc/`) so
the whole game can run on a PC through cil2c first, and a third one on WebGL 2 for browsers
(`web/cmgfx_web.c`, see [web/README.md](../web/README.md)). Everything below was built and run on
2026-12-13 in RPCS3 v0.0.42-19984 (Vulkan, Intel Iris Xe) and on the same PC with OpenGL 4.6;
nothing has run on a real PS3 yet.

| Path | What |
| --- | --- |
| `xna/native/rsx/cmgfx.h` | The API (plain C, shared by all backends) |
| `xna/native/rsx/cmgfx.c` | Device: init, command buffer ring, fences, render targets, viewport, clear, blend/sampler state, present |
| `xna/native/rsx/cmgfx_texture.c` | `.rsxt` and raw textures, render targets, texture binding with a sampler |
| `xna/native/rsx/cmgfx_sprite.c` | Sprite batching into the vertex ring, draw calls, blit |
| `xna/native/rsx/cmgfx_program.c` | External fragment programs (the Effect hook) and their constants |
| `xna/native/rsx/shaders/cmgfx_sprite.vcg/.fcg` | Default sprite vertex and fragment programs (Cg, compiled by `cgcomp`) |
| `xna/native/pc/cmgfx_pc.c`, `build.ps1` | PC backend (Win32 + OpenGL 2.x via `opengl32.lib`), MSVC build of the PC test |
| `ps3/rsx2d-test/` | Test program (PS3 and PC): synthetic readback checks, real-texture scene, throughput |

## 1. What the game needs (measured from its IL)

Read from `game.exe` (method bodies of `Game1.Initialize`, `SpriteTools.*`, `BloomDraw.Init`, ...)
and from the XNA 4.0 Graphics assembly for the enum values:

* Back buffer 1280x720, `SynchronizeWithVerticalRetrace = true`, `PreferMultiSampling = false`.
* Every `SpriteBatch.Begin` uses `SpriteSortMode.Deferred` (0). No `Begin` overload with a
  transform matrix is used (cmgfx supports one anyway).
* Blend states: `Opaque`, `AlphaBlend`, `Additive`, `NonPremultiplied`, and one custom state
  built in `SpriteTools.Init` (`blendSubtract`): `ColorSourceBlend = SourceAlpha (4)`,
  `ColorDestinationBlend = One (0)`, `ColorBlendFunction = ReverseSubtract (2)`, same for alpha,
  i.e. `dst - src * srcAlpha`. `SpriteTools.BeginAlpha` (the most used) is `NonPremultiplied`.
* Sampler states: `null` (SpriteBatch default `LinearClamp`) and `AnisotropicClamp` once
  (`BeginOpaqueSmooth`).
* Render targets, all `RenderTarget2D(device, w, h)` (Color, no depth, no mips): 1280x720
  (x3 in `Game1`, x1 `MotionBlur`, x2 `BossToast`), 256x256 (bloom), 200x340 (x4
  `PlayerCamRender`), 800x720 (`SquidRender`).
* Effects: only `EffectParameter.SetValue(float)` (51 sites) and `GraphicsDevice.Textures[1]`
  (a second texture for the motion-blur pass). No `Texture2D.SetData`, no `new Texture2D`.

## 2. API

All functions are in `cmgfx.h`. Handles are opaque pointers (`cmgfx_texture *`,
`cmgfx_program *`); no struct is passed by value. XNA enums are passed unchanged
(`CMGFX_BLEND_*`, `CMGFX_FUNC_*`, `CMGFX_FILTER_*`, `CMGFX_ADDRESS_*`, `CMGFX_SPRITE_FLIP_*`
have the XNA 4.0 values); colours are `Color.PackedValue` (R in bits 0-7, A in 24-31).

| XNA | cmgfx |
| --- | --- |
| `GraphicsDeviceManager` + `ApplyChanges` | `cmgfx_init_default(w, h, vsync)` or `cmgfx_init(&config)` |
| `GraphicsDevice.Clear(Color)` | `cmgfx_clear(CMGFX_CLEAR_TARGET\|..., color, depth, stencil)` |
| `GraphicsDevice.Viewport` | `cmgfx_set_viewport` / `cmgfx_get_viewport` |
| `GraphicsDevice.SetRenderTarget(rt)` | `cmgfx_set_render_target(rt or NULL)` (resets the viewport, as XNA does) |
| `GraphicsDevice.Textures[i] = t` | `cmgfx_set_texture(i, t)` |
| `BlendState` | `cmgfx_set_blend_state(cs, cd, cf, as, ad, af, factor, channels)`, presets `cmgfx_set_blend_opaque/alpha/additive/nonpremultiplied` |
| `SamplerState` | `cmgfx_set_sampler_state(unit, filter, u, v, w, maxAniso, mipBias, maxMipLevel)` |
| `SpriteBatch.Begin(..., effect, matrix)` | set blend, sampler 0, `cmgfx_set_program(p)`, then `cmgfx_sprite_begin(matrix16 or NULL)` |
| `SpriteBatch.Draw(...)` (all overloads) | `cmgfx_sprite_draw(tex, x, y, w, h, srcX, srcY, srcW, srcH, color, rotation, originX, originY, effects)` |
| `SpriteBatch.End()` | `cmgfx_sprite_end()` |
| `Texture2D` from content | `cmgfx_texture_create_rsxt(bytes, size, &err)` |
| `RenderTarget2D(device, w, h)` | `cmgfx_render_target_create(w, h, &err)` |
| `Dispose` | `cmgfx_texture_destroy` (deferred until the RSX is past it) |
| `Effect` (translated pixel shader) | `cmgfx_program_create(image, size, &err)`, `cmgfx_program_find_param`, `cmgfx_program_set_float/set_param`, `cmgfx_program_find_sampler` |
| `Game.Draw` end | `cmgfx_present()` |

`cmgfx_sprite_draw` takes the arguments the way XNA 4.0's `SpriteBatch` computes them: `(x, y)`
is the position (or `destinationRectangle.X/Y`), `(w, h)` the drawn size (source size x scale,
or the destination size), the origin is in source texels and is scaled by `w/srcW`, rotation is
clockwise in radians around the origin, and `SpriteEffects` swap the texture coordinates only
(`cornerOffsets[i ^ effects]`). Deferred sort mode needs no sorting: sprites are drawn in call
order; a draw call is issued per run of sprites with the same texture. `layerDepth` is ignored
(no depth buffer in Deferred mode).

Also: `cmgfx_blit(tex, x, y, w, h, filter)` (used by the scaled present),
`cmgfx_read_pixels(rt or NULL, ...)` / `cmgfx_read_front` (PPU readback, tests and
screenshots), `cmgfx_get_stats`, `cmgfx_finish`, `cmgfx_quit_requested` (PC window closed),
`cmgfx_texture_create_raw` (RSX-ready level data, used by the tests).

## 3. GCM call sequences (PS3)

**Init** (`cmgfx_init`)
1. `memalign(1 MB, io_size=32 MB)`, `rsxInit(&ctx, 1 MB, 32 MB, host)`; labels 200-202 zeroed.
2. Command buffer turned into one ring (section 6): `ctx->end` and `ctx->callback` replaced.
3. `videoGetState`/`videoGetResolution`/`videoConfigure` (XRGB, pitch `align64(w*4)`), after
   an RSX idle (`rsxSetWriteBackendLabel` + `rsxSetWaitLabel`); `gcmSetFlipMode(VSYNC or HSYNC)`.
4. Two display buffers and a Z24S8 buffer with `rsxMemalign(64 KB, size rounded to 64 KB)`,
   `gcmSetDisplayBuffer`.
5. Vertex ring: `memalign(1 MB, 4 MB)` + `gcmMapMainMemory`. Fragment-program ring:
   `rsxMemalign(64, 256 KB)` in local memory.
6. Sprite programs: `rsxVertexProgramGetUCode`, attributes `position`/`color`/`texcoord`,
   constants `row0..row3`; default fragment program copied once into local memory.
7. If the back buffer size differs from the display (or `force_offscreen`), an offscreen
   1280x720 render target is the back buffer and present scales it.
8. XNA device defaults: `BlendState.Opaque`, `SamplerState.LinearWrap` on all units.

**Sprite batch state** (first flush after `cmgfx_sprite_begin`): depth test/write off, cull off,
alpha test off, stencil off, smooth shading, user clip planes off; blend
(`rsxSetBlendEnable`, `rsxSetBlendFunc`, `rsxSetBlendEquation`, `rsxSetBlendColor`,
`rsxSetColorMask`); `rsxLoadVertexProgram` + four `rsxSetVertexProgramParameter` (the matrix
rows); all vertex attributes except 0/3/8 disabled.

**Flush** (texture change, ring chunk full, `cmgfx_sprite_end`): `cmgfx_cmd_reserve(16 KB)`;
per texture unit used: `rsxInvalidateTextureCache`, `rsxLoadTexture`, `rsxTextureControl`
(LOD range, anisotropy), `rsxTextureFilter`, `rsxTextureWrapMode`; fragment program instance
upload if needed, `rsxLoadFragmentProgramLocation(..., GCM_LOCATION_RSX)`;
`rsxBindVertexArrayAttrib` x3 (`GCM_LOCATION_CELL`, stride 20), `rsxInvalidateVertexCache`,
`rsxDrawVertexArray(GCM_TYPE_QUADS, 0, 4 * sprites)`.

**Render target switch**: when leaving a render target, `rsxSetWriteBackendLabel(201, v)` +
`rsxSetWaitLabel(201, v)` (the FIFO waits for the backend: all writes to the target are done)
and `rsxInvalidateTextureCache`; then `rsxSetSurface` (A8R8G8B8, linear, the target's pitch,
shared Z24S8) and the viewport (`rsxSetViewport` with scale `(w/2, -h/2)`, offset
`(x + w/2, y + h/2)`, `rsxSetScissor`, `rsxSetViewportClip`).

**Present**: end an open batch; back to the back buffer; if offscreen: barrier, surface = display
buffer, clear black, `cmgfx_blit` letterboxed; then wait for the previous flip
(`gcmGetFlipStatus`, 2 s timeout), `gcmResetFlipStatus`, `gcmSetFlip`, `rsxFlushBuffer`,
`gcmSetWaitFlip`; free textures whose fence has passed; surface = next back buffer.

## 4. Memory placement

| What | Where | Alignment / size |
| --- | --- | --- |
| Command buffer (1 MB ring) | main memory, start of the 32 MB `rsxInit` block (I/O offset 0x1000 up) | |
| Sprite vertex ring | main memory, `memalign` + `gcmMapMainMemory` (I/O offset 0x02000000), `GCM_LOCATION_CELL` | 4 MB, 16 chunks of 256 KB |
| Fragment program instances | RSX local memory ring | 256 KB, 8 chunks of 32 KB, 64-byte aligned copies |
| Display buffers x2, Z24S8 | RSX local memory | 64 KB aligned, padded to 64 KB |
| Render targets (A8R8G8B8, linear) | RSX local memory | pitch `align64(w*4)`, 64 KB aligned, padded to 64 KB |
| Textures (`.rsxt` level data, unchanged) | RSX local memory, `rsxMemalign(128, ...)` | exact chain size |
| Default fragment program, programs without constants | RSX local memory | 64 |

Measured in the test run: 8 converted textures + test textures = 2563 KB of local memory.
Texture data is copied by the PPU through the local-memory mapping (`0xC0000000`); a DMA
upload (`rsxSetTransferData`) would be faster on hardware and is not done yet.

## 5. State mapping tables

**Blend factors** (`Blend` -> GCM)

| XNA | value | GCM |
| --- | --- | --- |
| One | 0 | `GCM_ONE` |
| Zero | 1 | `GCM_ZERO` |
| SourceColor | 2 | `GCM_SRC_COLOR` |
| InverseSourceColor | 3 | `GCM_ONE_MINUS_SRC_COLOR` |
| SourceAlpha | 4 | `GCM_SRC_ALPHA` |
| InverseSourceAlpha | 5 | `GCM_ONE_MINUS_SRC_ALPHA` |
| DestinationColor | 6 | `GCM_DST_COLOR` |
| InverseDestinationColor | 7 | `GCM_ONE_MINUS_DST_COLOR` |
| DestinationAlpha | 8 | `GCM_DST_ALPHA` |
| InverseDestinationAlpha | 9 | `GCM_ONE_MINUS_DST_ALPHA` |
| BlendFactor | 10 | `GCM_CONSTANT_COLOR` (+ `rsxSetBlendColor`) |
| InverseBlendFactor | 11 | `GCM_ONE_MINUS_CONSTANT_COLOR` |
| SourceAlphaSaturation | 12 | `GCM_SRC_ALPHA_SATURATE` |

**Blend functions**: Add 0 -> `GCM_FUNC_ADD`, Subtract 1 -> `GCM_FUNC_SUBTRACT`,
ReverseSubtract 2 -> `GCM_FUNC_REVERSE_SUBTRACT`, Min 3 -> `GCM_FUNC_MIN`, Max 4 -> `GCM_FUNC_MAX`.
A state equal to One/Zero/Add for colour and alpha is emitted as `rsxSetBlendEnable(FALSE)`.
`ColorWriteChannels` -> `rsxSetColorMask`.

| Preset | colour src, dst, func | alpha src, dst, func |
| --- | --- | --- |
| Opaque | One, Zero, Add (blending off) | same |
| AlphaBlend | One, InverseSourceAlpha, Add | same |
| Additive | SourceAlpha, One, Add | same |
| NonPremultiplied | SourceAlpha, InverseSourceAlpha, Add | same |
| game `blendSubtract` | SourceAlpha, One, ReverseSubtract | same |

**Texture filters** (`TextureFilter` -> min with mips / min without mips / mag); a texture with
one level always gets the "without mips" minification filter.

| XNA | value | min (mips) | min (1 level) | mag |
| --- | --- | --- | --- | --- |
| Linear | 0 | LINEAR_MIPMAP_LINEAR | LINEAR | LINEAR |
| Point | 1 | NEAREST_MIPMAP_NEAREST | NEAREST | NEAREST |
| Anisotropic | 2 | LINEAR_MIPMAP_LINEAR + `MaxAnisotropy` -> `GCM_TEXTURE_MAX_ANISO_n` | LINEAR | LINEAR |
| LinearMipPoint | 3 | LINEAR_MIPMAP_NEAREST | LINEAR | LINEAR |
| PointMipLinear | 4 | NEAREST_MIPMAP_LINEAR | NEAREST | NEAREST |
| MinLinearMagPointMipLinear | 5 | LINEAR_MIPMAP_LINEAR | LINEAR | NEAREST |
| MinLinearMagPointMipPoint | 6 | LINEAR_MIPMAP_NEAREST | LINEAR | NEAREST |
| MinPointMagLinearMipLinear | 7 | NEAREST_MIPMAP_LINEAR | NEAREST | LINEAR |
| MinPointMagLinearMipPoint | 8 | NEAREST_MIPMAP_NEAREST | NEAREST | LINEAR |

**Address modes**: Wrap 0 -> `GCM_TEXTURE_REPEAT`, Clamp 1 -> `GCM_TEXTURE_CLAMP_TO_EDGE`,
Mirror 2 -> `GCM_TEXTURE_MIRRORED_REPEAT`. `MipMapLevelOfDetailBias` -> `rsxTextureFilter` bias
(signed 1.4.8 fixed point); `MaxMipLevel` -> minimum LOD of `rsxTextureControl`, maximum LOD =
levels - 1.

**Texture formats**: the `.rsxt` GCM format byte is passed as is (PSL1GHT's `rsxLoadTexture`
ORs in 0x80 and the border bit); remap word from the header (0xAAE4 identity). Accepted:
B8, A1R5G5B5, A4R4G4B4, R5G6B5, A8R8G8B8 (swizzled power-of-two or linear), DXT1/23/45
(linear only). The chain size is checked against the header's data size.

## 6. Vertex format, programs, synchronisation

**Vertex** (20 bytes, big-endian): `float x, y` (pixels of the current target, attribute
POSITION = 0), `float u, v` (TEXCOORD0 = 8), `u8 r, g, b, a` (COLOR0 = 3,
`GCM_VERTEX_DATA_TYPE_U8` normalised). Quads (`GCM_TYPE_QUADS`), corners TL, TR, BR, BL.

**Projection**: XNA's `CreateOrthographicOffCenter(0, w, h, 0, 0, 1)` times the `Begin`
matrix, passed as four vertex-program constants (rows for column vectors). XNA's half-pixel
shift for Direct3D 9 is not applied: the RSX (like OpenGL) samples pixel centres at +0.5, and
1:1 draws come out texel-exact (tests below).

**Default programs**: vertex `out = rows . (x, y, 0, 1)`, colour and texcoord passed on;
fragment `tex2D(texture, uv) * color` (XNA's SpriteBatch pixel shader).

**Effect hook** (`cmgfx_program_*`): an external fragment program is a cgcomp `.fpo` image. The
contract with the sprite vertex program: inputs `TEXCOORD0` (float2) and `COLOR0`, the sprite
texture on `TEXUNIT0`, other samplers on the units the game sets with `Textures[i]`. RSX
fragment programs keep their constants inside the microcode (one 16-byte block after each
instruction that reads a uniform, halfwords of every word swapped). cmgfx patches a private copy
of the microcode on the PPU (`cmgfx_program_set_param`) and, before the next draw that uses
changed constants, copies it into the program ring and points the RSX at the copy with
`rsxLoadFragmentProgramLocation`. Programs without constants live in one fixed copy.

**Synchronisation**
* Fences: `rsxSetWriteBackendLabel(200, ++n)` (written when the pipeline has finished all
  earlier work); `cmgfx_fence_passed` compares with wrap-around; waits poll with `usleep(10)`
  and give up after 3 s (counted in `stats.timeouts`).
* Vertex ring and program ring: each is split into chunks. Moving to a new chunk emits a fence
  that closes the old one (after the draws that read it) and waits for the fence that closed the
  new one last time, so the PPU never overwrites data the RSX may still read. A program instance
  is re-uploaded if its chunk may have been reused (generation check).
* Command buffer: one 1 MB ring wrapped by `cmgfx_cmd_reserve()` between PSL1GHT calls: when
  less than 64 KB is left it writes a JUMP to the start, sets PUT there and waits until
  GET = start (the RSX has consumed everything), then writing restarts at the start.
* Render target -> texture: backend label + `rsxSetWaitLabel` + texture cache invalidate when
  leaving a target.
* Destroy: a texture gets a fence and is freed in a later `cmgfx_present` once the fence passed.
* Flip: the PPU waits for the previous flip before queueing the next; `gcmSetWaitFlip` after it.

## 7. PC backend (`xna/native/pc/`)

Same header, Win32 window + OpenGL 2.x compatibility context (functions beyond 1.1 through
`wglGetProcAddress`), built with MSVC 2022 (`.\xna\native\pc\build.ps1`). Differences:
* `.rsxt` level data is decoded on the CPU to RGBA8 with the converter's rounding
  (`content/texture.py`: 565 expansion by bit replication, `floor` interpolation in doubles,
  DXT5 alpha codes, DXT3 nibbles), swizzled data is unswizzled, the remap word is applied. The
  PC decode is therefore identical to the converter's PNGs (0 differing pixels below).
* The back buffer is a framebuffer object; all targets keep row 0 at the top, like RSX
  surfaces; `cmgfx_present` draws it letterboxed into the window and swaps (vsync with
  `wglSwapIntervalEXT`).
* Effects are GLSL 1.20 fragment shaders (varyings `v_tex`, `v_color`; sampler units from
  `//!unit <name> <n>` lines; `tex0` defaults to unit 0); `.fpo` images do not run there.
* No rings or fences (OpenGL copies client vertex arrays at draw time).

## 8. Tests (`ps3/rsx2d-test`)

The same sources build for the PS3 (`.\ps3\build.ps1`) and the PC (`.\xna\native\pc\build.ps1`).
Inputs are never in the repository: the converted `.rsxt` files and the converter's own level-0
decode as `<name>.rgba` (`"RGBA"`, u16 w, u16 h big-endian, RGBA bytes, made from
`convert_content.py --png`) go to `/dev_hdd0/data/cmtest/` (RPCS3: `dev_hdd0\data\cmtest\`;
`/dev_hdd0/tmp` is emptied by RPCS3 at every boot). Readbacks go to `.../cmtest/out/`.
RPCS3 is started with `ps3/rsx2d-test/rpcs3-rsx2d.yml` (interpreter PPU, synchronous shader
compilation, Write Color Buffers, Strict Texture Flushing). The synthetic suite runs twice; the
first pass is a warm-up whose results are only counted.

Results of the final PS3 run (RPCS3, interpreter PPU) and of the PC run:

| Check | PS3 / RPCS3 | PC / OpenGL |
| --- | --- | --- |
| Synthetic suite (36 checks: geometry, 5 blend modes + tint, point/linear/wrap/clamp/mirror, 4 flips, rotations, origin, source rect, transform matrix, swizzled texture, blit, render target 200x340 read/round trip/alpha, RT->RT downscale, fragment-program constants x4 + program ring wrap (3000 constant sets), vertex ring wrap 3 x 160,000 sprites) | 36 PASS (warm-up 36/36) | 36 PASS |
| Exactness of the synthetic checks | all exact except bilinear (3763/4096 exact, max err 1), tinted alpha blend (215/256, max 1), one constant set with x.5 values (64/256, max 1), RT->RT downscale (16904/17000, max 1) | |
| 8 real textures 1:1, Point and Linear, vs converter decode | 16 PASS: A8R8G8B8 swizzled `icons` and linear NPOT `hat_glassesdarklens` exact; DXT max err 1 (exact: mapback0 47.6 %, babycharlie 92.5 %, bartender 95.4 %, glow 59.5 %, skalogo 98.4 %, Arial 100 %) | 16 PASS, all 0 differing pixels |
| Scene frame 30, 800,952 px outside the animated area vs CPU composite | PASS, 466,599 exact, max err 2, mean 0.14/channel | PASS, 800,952 exact |
| Scene frame rate | 60.1 FPS | ~54 FPS (window present on this laptop) |
| Total | 58 PASS, 0 FAIL | 58 PASS, 0 FAIL |

The DXT differences on the RSX path are the host GPU's BC decoder in RPCS3 against the
converter's reference rounding (max 1 level per channel); they say nothing yet about the real
RSX's DXT unit.

**Throughput** (alpha-blended 32x32 sprites, random position and rotation, 90 frames each, vsync
on): see the table in section 9 of the final report for the LLVM numbers; with the interpreter
PPU in RPCS3 the limit is the interpreted PPU code, not the RSX: one texture: 1000 sprites/frame
60.0 FPS (PPU submit 6.7 ms), 2000 57.2 FPS (15.3 ms), 4000 30.5 FPS, 8000 20.0 FPS, 16000
10.4 FPS; texture switch on every sprite: 1000 48.7 FPS (20 ms), 2000 25.0 FPS. These are
emulator numbers, not hardware numbers.

## 9. Pitfalls found

* **PSL1GHT command buffer callback.** The `rsxSet*` functions in this PSL1GHT build load
  `context->current` before the space check and, after calling the context callback, write the
  command at the old position and set `current = old + size` (the context fields are declared
  `__restrict`, see the disassembly of `rsxSetBlendEnable`). Any callback that moves `current`
  (the system one moves it to the next 32 KB segment) is undone, and the stream runs off the end
  of the command buffer. hello_rsx never reached the end of its buffer; cmgfx did after ~1 MB
  of commands and RPCS3 then executed vertex data ("FIFO error: possible desync", GET at
  0x02000000 = the vertex ring). Fix: cmgfx wraps the buffer itself between PSL1GHT calls
  (`cmgfx_cmd_reserve`); the callback only extends `end` as a safety net.
* **`rsxSetFragmentProgramParameter`** in this PSL1GHT build never reads the `value` argument for
  float1-4 parameters (the disassembly zeroes a 16-byte buffer and transfers it), which is why
  hello_rsx saw the constant stay 0. cmgfx patches microcode copies on the PPU instead.
* **RPCS3 empties `/dev_hdd0/tmp` at boot**; test data lives in `/dev_hdd0/data/cmtest`.
* **RPCS3 writes `RPCS3.log`/`TTY.log` late** (they stay empty while it runs and are lost if it is
  killed), and two RPCS3 instances share the log folder (the second one stopped with a fatal
  error). The test also writes its own output to `out/tty.txt`; the runner waits until no other
  RPCS3 is running.
* **RPCS3 surface write-back** (Write Color Buffers): with 64/128-byte aligned surfaces, PPU
  reads of a render target showed only its clear colour, not the sprites; with 64 KB aligned,
  64 KB padded surfaces they are exact. Even then the last 32 bytes of a 1280x720 surface
  (pixels 1272-1279 of row 719) are intermittently stale in guest memory (8 of 8 in the final
  run's mapback0 readbacks, 0 of 8 in the scene readback). A probe draws the same content into
  a 1280x720 render target and samples it on the GPU: those pixels are right there, so this is
  the emulator's copy back to memory, not rendering. Full-surface checks leave those 8 pixels
  out and print them as INFO. Real hardware has no such copy.
* `Shader Mode: Async...` can skip the first draws with a new program; the test config uses
  `Legacy Recompiler (single-threaded)`, and the suite runs a warm-up pass.

## 10. Not done / not verified

* Nothing has run on a real PS3: RSX behaviour (DXT decode, swizzle, linear mip-chain pitch,
  NPOT wrap modes, barrier and flip timing) is as RPCS3 implements it.
* The scaled present path with an offscreen back buffer (`force_offscreen` or a non-720p
  display) is only covered through `cmgfx_blit` (exact 2x point test); a whole run with an
  offscreen back buffer was not made.
* Textures are uploaded by PPU stores into local memory; no DMA, no main-memory fallback when
  local memory runs out, no dynamic `SetData` (the game does not use it).
* Depth/stencil clears are emitted but never tested (the game draws 2D only).
* XNA 4.0 flips only texture coordinates for `SpriteEffects` (as MonoGame does); this should be
  checked against the PC build of the game.
* The command buffer wrap drains the RSX completely once per 1 MB of commands (a stall of up to
  one frame's work); a two-half scheme would avoid it.
