#!/bin/bash
# Builds the PS3 programs inside the WSL1 Arch distro (called by build.ps1).
# WSL1 is slow on /mnt/c, so the sources are copied to the Linux filesystem,
# built there, and only the outputs are copied back to ps3/build/.
#
#   build.sh [all|pkg|clean|runtime-check]
set -e
ACTION=${1:-all}

export PS3DEV=${PS3DEV:-/usr/local/ps3dev}
export PSL1GHT=${PSL1GHT:-$PS3DEV}
export PATH=$PS3DEV/bin:$PS3DEV/ppu/bin:$PS3DEV/spu/bin:$PATH
# cgcomp dlopens NVIDIA's libCg.so (Cg Toolkit 3.1), installed next to the toolchain
export LD_LIBRARY_PATH=$PS3DEV/cg/lib64${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"   # .../charlie-murder-ps3/ps3 (on /mnt/c)
REPO="$(dirname "$HERE")"
WORK=${PS3_WORK:-/root/cm-ps3-build}
OUT="$HERE/build"

command -v ppu-gcc >/dev/null || { echo "ppu-gcc not found under $PS3DEV"; exit 1; }

if [ "$ACTION" = "runtime-check" ]; then
    # Compile every runtime/*.c with the PS3 compiler, objects only (no link).
    SRC="$REPO/runtime"
    [ -d "$SRC" ] || { echo "no runtime/ directory"; exit 0; }
    rm -rf "$WORK/runtime" && mkdir -p "$WORK/runtime" && cp -r "$SRC/." "$WORK/runtime/"
    cd "$WORK/runtime"
    fail=0; n=0
    mkdir -p "$OUT/runtime-check"
    : > "$OUT/runtime-check/log.txt"; : > "$OUT/runtime-check/summary.txt"
    while IFS= read -r f; do
        n=$((n+1))
        incs=$(find . -type d -printf '-I%p ')
        if ppu-gcc -O2 -std=c99 -mcpu=cell -I"$PSL1GHT/ppu/include" $incs -c "$f" -o "/tmp/rtcheck_$n.o" >>"$OUT/runtime-check/log.txt" 2>&1; then
            echo "OK   $f" | tee -a "$OUT/runtime-check/summary.txt"
        else
            echo "FAIL $f" | tee -a "$OUT/runtime-check/summary.txt"; fail=$((fail+1))
        fi
    done < <(find . -name '*.c' | sort)
    echo "runtime-check: $n files, $fail failed (details in ps3/build/runtime-check/log.txt)"
    exit 0
fi

mkdir -p "$WORK"
rm -rf "$WORK/ps3.src"
mkdir -p "$WORK/ps3.src"
# copy sources, not build output
( cd "$HERE" && tar --exclude='./build' --exclude='*/build' -cf - . ) | ( cd "$WORK/ps3.src" && tar xf - )
# keep incremental objects between runs
mkdir -p "$WORK/ps3"
cp -r "$WORK/ps3.src/." "$WORK/ps3/"
cd "$WORK/ps3"
sed -i 's/\r$//' Makefile */Makefile

case "$ACTION" in
    clean) make clean; rm -rf "$OUT"; exit 0 ;;
    pkg)   make all && make pkg ;;
    *)     make all ;;
esac

mkdir -p "$OUT"
for d in */; do
    d=${d%/}
    [ -f "$d/Makefile" ] || continue
    mkdir -p "$OUT/$d"
    # <name>.elf        stripped + sprxlinker'd: bootable in RPCS3 / ps3load
    # <name>.debug.elf  unstripped, imports not fixed up: for addr2line/gdb only
    [ -f "$d/build/$d.elf" ] && cp -f "$d/build/$d.elf" "$OUT/$d/$d.elf"
    [ -f "$d/$d.elf" ] && cp -f "$d/$d.elf" "$OUT/$d/$d.debug.elf"
    for f in "$d/$d.self" "$d/$d.fake.self" "$d/$d.pkg" "$d/$d.gnpdrm.pkg"; do
        if [ -f "$f" ]; then cp -f "$f" "$OUT/$d/"; fi
    done
done
ls -la "$OUT"/*/
