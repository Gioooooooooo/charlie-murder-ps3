#!/bin/bash
# Builds Charlie Murder for the PS3 inside the WSL1 Arch distro (called by build_game.ps1).
#
#   build_game.sh <generated dir> <output dir> [GAME_OPT]
#
# Lays out a build tree on the Linux filesystem (WSL1 is slow on /mnt/c): the generated game C
# (cil2c --split: game.h, game_data.c, game_NN.c),
# runtime/, xna/native/*.[ch], xna/native/monocypher, xna/native/rsx (cmgfx + shaders) and ps3/charlie, then
# runs ps3/charlie/Makefile there and copies the results to <output dir>:
#   charlie.elf        stripped + sprxlinker'd, bootable
#   charlie.debug.elf  with symbols, for ppu-addr2line
#   charlie.self / charlie.fake.self, PARAM.SFO
set -e
GEN="$1"
OUT="$2"
GAME_OPT="${3:--O1}"
[ -f "$GEN/game.h" ] || { echo "usage: build_game.sh <generated dir with game.h> <output dir> [GAME_OPT]"; exit 2; }

export PS3DEV=${PS3DEV:-/usr/local/ps3dev}
export PSL1GHT=${PSL1GHT:-$PS3DEV}
export PATH=$PS3DEV/bin:$PS3DEV/ppu/bin:$PS3DEV/spu/bin:$PATH
export LD_LIBRARY_PATH=$PS3DEV/cg/lib64${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"   # .../charlie-murder-ps3/ps3
REPO="$(dirname "$HERE")"
WORK=${PS3_WORK:-/root/cm-ps3-build}/charlie

mkdir -p "$WORK/generated" "$WORK/source" "$WORK/runtime" "$WORK/xna" "$WORK/cmgfx/shaders"
# copy only what changed, so make rebuilds only that (the game file takes long)
sync_file() { if [ ! -f "$2" ] || [ "$(cksum < "$1")" != "$(cksum < "$2")" ]; then cp -f "$1" "$2"; fi; }
for f in "$GEN"/game*.c "$GEN"/game.h; do sync_file "$f" "$WORK/generated/$(basename "$f")"; done
for f in "$WORK"/generated/game*.c; do [ -f "$GEN/$(basename "$f")" ] || rm -f "$f" "$WORK/build/$(basename "${f%.c}").o"; done
sync_file "$HERE/charlie/Makefile" "$WORK/Makefile"
sed -i 's/\r$//' "$WORK/Makefile"
for f in "$HERE"/charlie/source/*.c; do sync_file "$f" "$WORK/source/$(basename "$f")"; done
mkdir -p "$WORK/runtime/platform"
for f in "$REPO"/runtime/*.c "$REPO"/runtime/*.h; do sync_file "$f" "$WORK/runtime/$(basename "$f")"; done
for f in "$REPO"/runtime/platform/*; do sync_file "$f" "$WORK/runtime/platform/$(basename "$f")"; done
for f in "$REPO"/xna/native/xna_native.c "$REPO"/xna/native/xna_native.h "$REPO"/xna/native/xna_net.c \
         "$REPO"/xna/native/xna_crypto.c "$REPO"/xna/native/xna_crypto.h "$REPO"/xna/native/xna_celllink.c "$REPO"/xna/native/xna_celllink.h "$REPO"/xna/native/monocypher/monocypher.c "$REPO"/xna/native/monocypher/monocypher.h \
         "$REPO"/xna/native/xbox_pad.c "$REPO"/xna/native/xbox_pad.h; do sync_file "$f" "$WORK/xna/$(basename "$f")"; done
for f in "$REPO"/xna/native/rsx/*.c "$REPO"/xna/native/rsx/*.h; do sync_file "$f" "$WORK/cmgfx/$(basename "$f")"; done
for f in "$REPO"/xna/native/rsx/shaders/*; do sync_file "$f" "$WORK/cmgfx/shaders/$(basename "$f")"; done
mkdir -p "$WORK/audio"   # audio runtime (docs/AUDIO.md)
for f in "$REPO"/xna/native/audio/*.c "$REPO"/xna/native/audio/*.h; do sync_file "$f" "$WORK/audio/$(basename "$f")"; done

cd "$WORK"
echo "build_game.sh: $(ls generated/game*.c | wc -l) generated C files, $(cat generated/game*.c | wc -c) bytes, GAME_OPT=$GAME_OPT, $(nproc) jobs"
start=$(date +%s)
make -j"$(nproc)" GAME_OPT="$GAME_OPT"
echo "build_game.sh: make took $(( $(date +%s) - start )) s"

# installed game folder (dev_hdd0/game/<APPID>): PARAM.SFO and an NPDRM EBOOT.BIN, made the way
# PSL1GHT's ppu_rules make them for a .pkg
sfo --title "Charlie Murder (cil2c port)" --appid "CMUR00001" -f "$PSL1GHT/bin/sfo.xml" PARAM.SFO
make_self_npdrm build/charlie.elf EBOOT.BIN UP0001-CMUR00001_00-0000000000000000 > /dev/null

mkdir -p "$OUT"
cp -f build/charlie.elf "$OUT/charlie.elf"
cp -f charlie.elf "$OUT/charlie.debug.elf"
for f in charlie.self charlie.fake.self PARAM.SFO EBOOT.BIN build/charlie.elf.map; do [ -f "$f" ] && cp -f "$f" "$OUT/"; done
# XMB icons (made from the game's own art, so never in the repository: tools/make_ps3_icons.py,
# or the PKG builder, which passes its folder in CM_ICONS)
ICONS="${CM_ICONS:-$REPO/ps3/icons}"
for f in ICON0.PNG PIC0.PNG PIC1.PNG; do [ -f "$ICONS/$f" ] && cp -f "$ICONS/$f" "$OUT/$f"; done
ls -la "$OUT"
