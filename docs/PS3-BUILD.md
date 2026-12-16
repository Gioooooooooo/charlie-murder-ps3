# Building for the PS3

How PS3 builds are made on this Windows PC, what `ps3/hello_rsx` does, and how to run a
build in RPCS3 and on a real console. Everything below was done and checked on
2026-12-13; anything not yet tried is marked as such.

## Toolchain

| Part | Version / source |
| --- | --- |
| PPU compiler | `powerpc64-ps3-elf-gcc` (`ppu-gcc`) 13.2.0, binutils, gdb |
| SPU compiler | `spu-gcc` (same build) |
| C library | newlib (PPU), with PSL1GHT's `librt` syscall layer |
| SDK | PSL1GHT: `librsx`, `libgcm_sys`, `libio`, `libsysutil`, `liblv2`, `libaudio`, ... in `ppu/lib`, headers in `ppu/include` |
| Host tools | `sprxlinker`, `make_self`, `make_self_npdrm`, `fself`, `pkg`, `package_finalize`, `sfo`, `cgcomp`, `bin2s`, `ps3load`, `raw2h` in `bin/` |
| Ports | `portlibs/ppu` from ps3libraries |
| Shader compiler | PSL1GHT `cgcomp` (Cg source to RSX vertex/fragment program binaries). It `dlopen()`s NVIDIA's `libCg.so` from the Cg Toolkit 3.1, which is installed next to the toolchain. |

Location: `/usr/local/ps3dev` inside the WSL distro `Arch` (the path the toolchain was
built for, so `PS3DEV=PSL1GHT=/usr/local/ps3dev` and the stock `ppu_rules` work unchanged).
`libCg.so` is in `/usr/local/ps3dev/cg/lib64`.

### How it was installed (no Docker)

Docker Desktop cannot run on this PC (hardware virtualization is off in firmware, so WSL2
fails with `HCS_E_HYPERV_NOT_INSTALLED`). The Arch distro runs under **WSL1**, which needs
no virtualization. The toolchain is taken from a Docker image anyway, just without Docker:

1. `mlafeldt/ps3dev` no longer exists on Docker Hub (the registry answers `UNAUTHORIZED`
   for it, which is what it says for missing repositories). The maintained images found by
   the Docker Hub search are `hldtux/ps3dev` (updated 2026-09) and `zeldin/ps3dev-docker`
   (2026-07). `hldtux/ps3dev:latest` was used. Its config shows how it was built:
   `git clone https://github.com/humbertodias/ps3toolchain && ./toolchain.sh` on Debian
   trixie, installing to `/usr/local/ps3dev`.
2. An anonymous pull token comes from `auth.docker.io`, the amd64 manifest
   (`sha256:c073b0a4...aa348`) and the layer blobs from `registry-1.docker.io`. The 4th layer
   (`sha256:8c1a2eae...a534c`, 243 MB gzip) is the whole `/usr/local/ps3dev` tree; it is
   unpacked into the distro. The other layers are the Debian base and build packages and are
   not needed: the host tools are ordinary x86-64 glibc programs and ran on Arch with no extra
   packages.
3. `cgcomp` stops with "Unable to load Cg" until `libCg.so` is present. It comes from
   `https://developer.download.nvidia.com/cg/Cg_3.1/Cg-3.1_April2012_x86_64.tgz`
   (sha256 `e8ff01e6...9878`); only `usr/lib64/libCg.so` is used.

`ps3/toolchain/install-toolchain.sh` does all three steps with the digests and checksums
pinned (run it as root in the distro). It was re-run from scratch to check it.

### WSL1 notes

* Builds run on the Linux filesystem: `ps3/build.sh` copies `ps3/` to
  `/root/cm-ps3-build/ps3`, builds there and copies only the outputs back to
  `ps3/build/<program>/`. WSL1 file access to `/mnt/c` is slow.
* The distro's default user is root; `build.ps1` passes `-u root` explicitly.
* The scripts are stored with LF line endings; `build.sh` strips CRs from the makefiles it
  copies in case an editor adds them.

## Building

From PowerShell in the repository:

```powershell
.\ps3\build.ps1                          # build everything -> ps3\build\<program>\
.\ps3\build.ps1 -Action pkg              # also make NPDRM .pkg files
.\ps3\build.ps1 -Action clean
.\ps3\build.ps1 -Action runtime-check    # ppu-gcc -O2 -std=c99 -c on every runtime\*.c
.\ps3\build.ps1 -Run                     # build, then boot hello_rsx in RPCS3
```

`build.ps1` runs `wsl -d Arch -u root -- bash ps3/build.sh <action>`. Inside the distro,
`ps3/Makefile` builds each program directory; `ps3/hello_rsx/Makefile` follows the PSL1GHT
sample layout and includes `$(PSL1GHT)/ppu_rules`.

Outputs in `ps3/build/hello_rsx/` (git-ignored):

| File | What it is |
| --- | --- |
| `hello_rsx.elf` | stripped and run through `sprxlinker`. Boot this in RPCS3 or send it with `ps3load`. |
| `hello_rsx.debug.elf` | linked ELF with symbols, imports **not** fixed up. For `ppu-addr2line`/`ppu-gdb` only, not for booting. |
| `hello_rsx.self` | `make_self` (CEX SELF, signed with the homebrew keys the tool ships) |
| `hello_rsx.fake.self` | `fself` (fake-signed SELF) |
| `hello_rsx.pkg`, `hello_rsx.gnpdrm.pkg` | from `-Action pkg`: NPDRM package (`make_self_npdrm` + `sfo` + `pkg`), and the same package after `package_finalize`. Content ID `UP0001-CMRD00001_00-0000000000000000`. |

Compiler flags: `-O2 -Wall -std=gnu99 -mcpu=cell -mhard-float -fmodulo-sched
-ffunction-sections -fdata-sections`. Shaders (`*.vcg`, `*.fcg`) are compiled by `cgcomp`
and linked in with `bin2s`, which also writes `vshader_vpo.h` / `fshader_fpo.h`
(`vshader_vpo[]`, `vshader_vpo_size`, ...).

Facts about the target worth knowing for the runtime: `ppu-gcc` defines `__PPU__`,
`__powerpc64__`, `__BIG_ENDIAN__` and `__LP64__` (pointers and `long` are 64-bit).

## hello_rsx

`ps3/hello_rsx/source/main.c`: clears the screen, draws a spinning quad with a 64x64
checkerboard texture through a Cg vertex and fragment program, double-buffered with vsync
flips. The DualShock changes colours: CROSS cycles the clear colour, CIRCLE cycles the tint,
START quits. Everything is printed to the TTY. Frame 120 is read back on the PPU and
written to `/dev_hdd0/tmp/hello_rsx_frame.bmp`.

### PSL1GHT / GCM calls used

Initialisation

* `memalign(1 MB, 32 MB)` then `rsxInit(&context, 0x100000, 0x2000000, host_addr)`: creates
  the GCM context, maps the 32 MB main-memory block into the RSX I/O space (offset 0 up) and
  puts the 1 MB command buffer at its start. In this PSL1GHT `rsxInit` also sets up the
  RSX local-memory heap used by `rsxMemalign`.
* `videoGetState`, `videoGetResolution`, `videoConfigure` (XRGB, pitch = width*4,
  resolution and aspect taken from the current video state), `gcmSetFlipMode(GCM_FLIP_VSYNC)`.
* `rsxMemalign(64, ...)` for two colour buffers and one Z24S8 depth buffer,
  `rsxAddressToOffset` to get their RSX offsets, `gcmSetDisplayBuffer(i, offset, pitch, w, h)`
  for both colour buffers.
* Shaders: `rsxVertexProgramGetUCode`, `rsxFragmentProgramGetUCode`; the fragment ucode is
  copied into `rsxMemalign(64, size)` memory (the RSX fetches fragment programs from memory,
  vertex programs are uploaded through the command buffer). `rsxVertexProgramGetAttrib`
  (`position` -> 0, `texcoord` -> 8), `rsxFragmentProgramGetAttrib` (`texture` -> unit 0),
  `rsxVertexProgramGetConst` (`rot`, `tint`).
* Texture: 64x64 A8R8G8B8 linear in `rsxMemalign(128, ...)` local memory, filled by the PPU.
* Vertex buffer: `memalign(1 MB, 1 MB)` + `gcmMapMainMemory(ptr, 1 MB, &offset)`, 4 vertices
  of `{x, y, z, w, u, v}` floats written by the PPU (big-endian, as the RSX expects).
* `sysUtilRegisterCallback(SYSUTIL_EVENT_SLOT0, ...)` (handles `SYSUTIL_EXIT_GAME`),
  `ioPadInit(7)`.

Per frame

* `rsxSetSurface` (X8R8G8B8 colour target 0 and Z24S8 depth, both `GCM_LOCATION_RSX`, linear).
* `rsxSetViewport` (scale `w/2, -h/2, 0.5`, offset `w/2, h/2, 0.5`), `rsxSetScissor`,
  `rsxSetViewportClip` (all 8).
* `rsxSetColorMask`, `rsxSetDepthTestEnable`, `rsxSetDepthWriteEnable`,
  `rsxSetCullFaceEnable`, `rsxSetBlendEnable`, `rsxSetShadeModel(GCM_SHADE_MODEL_SMOOTH)`,
  `rsxSetUserClipPlaneControl` (all disabled).
* `rsxSetClearColor`, `rsxSetClearDepthStencil`, `rsxClearSurface` (R, G, B, A, S, Z).
* `rsxInvalidateTextureCache(GCM_INVALIDATE_TEXTURE)`, `rsxLoadTexture` (format
  `A8R8G8B8 | LIN`, identity remap), `rsxTextureControl`, `rsxTextureFilter` (nearest),
  `rsxTextureWrapMode` (repeat).
* `rsxLoadVertexProgram`, `rsxSetVertexProgramParameter` (`rot`, `tint`),
  `rsxLoadFragmentProgramLocation(..., fp_offset, GCM_LOCATION_RSX)`.
* `rsxBindVertexArrayAttrib(..., vb_offset, 24, 4 or 2, GCM_VERTEX_DATA_TYPE_F32,
  GCM_LOCATION_CELL)` for position and texcoord, `rsxInvalidateVertexCache`,
  `rsxDrawVertexArray(GCM_TYPE_QUADS, 0, 4)`.
* Flip: `gcmGetFlipStatus` / `gcmResetFlipStatus` (wait for the previous flip),
  `gcmSetFlip(context, buffer)`, `rsxFlushBuffer`, `gcmSetWaitFlip`.
* `ioPadGetInfo`, `ioPadGetData` (`BTN_CROSS`, `BTN_CIRCLE`, `BTN_START`), `sysUtilCheckCallback`.

Synchronisation and shutdown

* "Wait for the RSX": `rsxSetWriteBackendLabel(255, v)` + `rsxFlushBuffer`, then poll
  `*gcmGetLabelAddress(255)` until it equals `v` (`rsxSetWaitLabel` is added before
  `videoConfigure`).
* Exit: `gcmSetWaitFlip`, `rsxFinish(context, 1)`, `ioPadEnd`.

`printf` goes to TTY channel 1 (newlib `write` -> lv2 syscall 403 `sys_tty_write` for fd 1
and 2); `stdout` is set unbuffered so lines appear immediately.

### Memory layout

As logged by the RPCS3 run (1280x720):

| What | Where | CPU address | RSX offset / location |
| --- | --- | --- | --- |
| I/O area incl. 1 MB command buffer | main memory, `memalign` | `0x40100000` (32 MB) | I/O offsets `0x00000000`-`0x01FFFFFF`, `GCM_LOCATION_CELL` |
| Vertex buffer block | main memory, `memalign` + `gcmMapMainMemory` | `0x42200000` (1 MB) | I/O offset `0x02000000`, `GCM_LOCATION_CELL` |
| Colour buffer 0 / 1 | RSX local memory, `rsxMemalign` | `0xCF57AFC0` / `0xCF1F6F80` | `0x0F57AFC0` / `0x0F1F6F80`, `GCM_LOCATION_RSX` |
| Depth buffer (Z24S8) | RSX local memory | `0xCEE72F40` | `0x0EE72F40` |
| Fragment program ucode | RSX local memory | | `0x0EE72F00` |
| Checkerboard texture | RSX local memory | | `0x0EE6EE80` |

* RSX local memory (256 MB VRAM) is mapped for the PPU at `0xC0000000`; the RSX offset is the
  address minus that base. The PSL1GHT heap hands out blocks from the top down. Render
  targets, depth, textures and fragment programs belong here.
* Main memory is visible to the RSX only through the I/O map: the `rsxInit` block plus any
  block added with `gcmMapMainMemory` (both 1 MB aligned, size a multiple of 1 MB). Use
  `GCM_LOCATION_CELL` with those offsets. Good for data the PPU rewrites often (dynamic
  vertices, upload staging); the RSX reads it more slowly than local memory.
* `rsxAddressToOffset` (= `gcmAddressToOffset`) converts either kind of address.

### Pitfalls found while bringing it up

* **Boot the `sprxlinker`'d ELF (or a SELF).** The ELF straight out of the linker has
  unpatched import stubs (RPCS3's loader lists none of its imported functions); the PSL1GHT
  rules only run `sprxlinker` on the stripped copy in `build/`. `build.sh` therefore ships
  that stripped, `sprxlinker`'d file as `hello_rsx.elf`.
* **Do not use `rsxSetFragmentProgramParameter` per frame (for now).** With this PSL1GHT
  build in RPCS3 the inline transfer that patches the constant into the fragment ucode is
  dropped (`NV3089_IMAGE_IN: Operation NOPed out due to empty regions`), so the constant stays
  0 and the quad rendered black, and about 2 s in (just after frame 120) RSX reported
  `FIFO error: possible desync event` and froze ("Dead FIFO commands queue state").
  Per-frame values now go through vertex-program constants (register writes) and reach the
  fragment program as `COLOR0`; this ran for 23,000+ frames with no error. Not yet checked
  on hardware.
* `cgcomp` needs `libCg.so` on `LD_LIBRARY_PATH` (`build.sh` sets it).

## Running in RPCS3

RPCS3 is in `C:\Users\gio\Desktop\rpcs3` (v0.0.42-19984). Changes made to it:

* **Firmware installed** (it had none, and RPCS3 refused to boot with "Firmware is missing").
  The official PS3 system software 4.93 was downloaded from Sony's update server
  (`ps3-updatelist.txt` -> `PS3UPDAT.PUP`, MD5 `a2b60b6ac1d2e49e230144345616927c`, kept in
  `C:\Users\gio\Documents\cm360-work\ps3fw\`) and installed with
  `rpcs3.exe --installfw <PUP>`, which filled `dev_flash`.
* No change to `config\config.yml`. Test boots use a **per-boot override**,
  `ps3/rpcs3-homebrew.yml`, passed with `--config`:
  * `PPU Decoder: Interpreter (static)` and `LLVM Precompilation: false`: with the defaults
    the first boot first LLVM-compiles every firmware module, which ran for minutes on this
    laptop with nothing visible.
  * `Shader Mode: Async Recompiler (multi-threaded)`: the default mode first builds 570
    "shader interpreter variants" before the game starts.
  * `Write Color Buffers: true`: so the PPU readback of frame 120 sees what the RSX drew.
  * `Log: sys_tty: Trace`: copies every TTY line into `RPCS3.log`.

```powershell
C:\Users\gio\Desktop\rpcs3\rpcs3.exe --no-gui --config <repo>\ps3\rpcs3-homebrew.yml <repo>\ps3\build\hello_rsx\hello_rsx.elf
```

TTY output is in `log\TTY.log`, the emulator log in `log\RPCS3.log`. The game window opens
full screen; with no pad configured RPCS3 maps the keyboard to pad 1 (X = CROSS,
C = CIRCLE, Enter = START). When the program returns, RPCS3 exits.

Result of the run (proof files in `C:\Users\gio\Documents\cm360-work\proof\`):

```
hello_rsx: rsxInit(cb=0x100000, io=0x2000000, host=0x40100000) -> 0, context=0x2c0ccc
hello_rsx: videoConfigure 1280x720 pitch 5120 -> 0
hello_rsx: gcmMapMainMemory(0x42200000, 1 MB) -> 0, I/O offset 0x02000000
hello_rsx: readback frame 120: centre=0xff202020 corner=0x00203060 quad(1/2,3/8)=0xff202020
hello_rsx: pad 0 CROSS -> clear colour 0x00602020
hello_rsx: pad 0 CIRCLE -> tint 1
hello_rsx: pad 0 START -> quit
hello_rsx: exiting after 23326 frames
```

60 FPS in the RPCS3 title bar; `hello_rsx_rpcs3_window.png` (blue clear colour, white/dark
checkerboard quad) and `hello_rsx_rpcs3_window_after_pad.png` (red clear colour, orange tint
after CROSS and CIRCLE) are window captures; `hello_rsx_frame120.png` is the PPU readback.

## Compiling runtime/ for the PPU

`.\ps3\build.ps1 -Action runtime-check` compiles every `runtime\**\*.c` with
`ppu-gcc -O2 -std=c99 -mcpu=cell` (objects only, no link) and writes
`ps3\build\runtime-check\summary.txt` and `log.txt`. On 2026-12-13 (`cil_gc.c`,
`cil_runtime.c`, `platform/cil_platform.c`) all three compiled, taking the `__PPU__` branch of
`cil_platform`; the only diagnostic was

```
cil_runtime.c:55:1: warning: 'noreturn' function does return
```

in `cil_throw`, because this newlib's `longjmp` is not declared `noreturn`.
## Running on a real PS3

The game itself has run on a HEN console: its `CMUR00001` folder was copied to
`/dev_hdd0/game/` over webMAN's FTP server and started from the XMB
([BENCHMARKS.md](BENCHMARKS.md#real-ps3)). The ways to run `hello_rsx` below have not been
tried on hardware.

Needs a console that runs unsigned code: **CFW** (e.g. Evilnat) or **HEN** (PS3HEN on a supported official or hybrid firmware).

* **Package:** `.\ps3\build.ps1 -Action pkg`, copy `hello_rsx.pkg` (or the
  `package_finalize`'d `hello_rsx.gnpdrm.pkg`) to the root of a FAT32 USB stick and install
  it from *Package Manager > Install Package Files* (with HEN enabled on HEN consoles). It
  appears on the XMB as "hello_rsx - Charlie Murder PS3 port" with the stock PSL1GHT icon.
* **No install:** run `ps3load` on the console (the PSL1GHT network loader), then on the PC
  `PS3LOAD=tcp:<console ip> ps3load ps3/build/hello_rsx/hello_rsx.self`. The TTY output then
  comes back over the network.
* **File managers:** multiMAN / webMAN can launch `hello_rsx.self` or `hello_rsx.fake.self`
  from the HDD or USB.

TTY output on hardware is only visible with a debug console, `ps3load`, or a TTY redirect
plugin; the readback BMP is written to `/dev_hdd0/tmp/hello_rsx_frame.bmp` either way.
