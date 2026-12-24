#!/usr/bin/env python3
"""Turn a user-supplied Charlie Murder XBLA package into a working tree for the port.

Steps:
  1. STFS-extract the LIVE package (every block SHA-1 checked).
  2. Decrypt/decompress game.exe.xex with an external XEX tool (this repo ships no keys).
  3. Carve the managed .NET assembly that the XEX wraps (StubBin.dll carries it as an
     embedded x86 PE image) into managed/game.exe.

usage:
    python extract_package.py PACKAGE WORK_DIR --xexunpack PATH_TO_xexunpack.py

The XEX tool must accept:  --raw-image OUT IN   (writes the PE memory image).
WORK_DIR must be outside this repository: it holds copyrighted game data.
"""
import argparse
import os
import struct
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from stfs_extract import Stfs  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def find_embedded_assembly(img):
    """Return (offset, length) of the first PE inside img (after the outer one) that has
    a CLI header (data directory 14), i.e. a managed assembly."""
    off = 1
    while True:
        off = img.find(b"MZ", off)
        if off < 0:
            raise ValueError("no embedded managed PE found")
        try:
            pe = off + struct.unpack_from("<I", img, off + 0x3C)[0]
            if img[pe:pe + 4] == b"PE\0\0":
                optsz = struct.unpack_from("<H", img, pe + 20)[0]
                opt = pe + 24
                magic = struct.unpack_from("<H", img, opt)[0]
                dd = opt + (96 if magic == 0x10B else 112)
                cli_rva, cli_size = struct.unpack_from("<II", img, dd + 14 * 8)
                if cli_rva and cli_size:
                    nsec = struct.unpack_from("<H", img, pe + 6)[0]
                    sec = opt + optsz
                    end = 0
                    for i in range(nsec):
                        rawsize, rawptr = struct.unpack_from("<II", img, sec + i * 40 + 16)
                        end = max(end, rawptr + rawsize)
                    return off, end
        except struct.error:
            pass
        off += 2


def xex_command(tool, out_img, xex):
    """Command line of the XEX2 unpacker: an xexunpack-style script/exe (--raw-image OUT IN) or
    xorloser's XexTool (-b OUT IN dumps the decrypted, decompressed basefile)."""
    name = os.path.basename(tool).lower()
    if name.endswith(".py"):
        return [sys.executable, tool, "--raw-image", out_img, xex]
    if name.startswith("xextool"):
        return [tool, "-b", out_img, xex]
    return [tool, "--raw-image", out_img, xex]


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("package", help="the LIVE package file, or a folder already extracted from it")
    ap.add_argument("work_dir")
    ap.add_argument("--xexunpack", required=True,
                    help="XEX2 unpacker: a script/exe that supports --raw-image OUT IN, or XexTool.exe")
    a = ap.parse_args()

    work = os.path.abspath(a.work_dir)
    if os.path.splitdrive(work)[0].lower() == os.path.splitdrive(REPO)[0].lower() and os.path.commonpath([work, REPO]) == REPO:
        sys.exit("refusing to extract game data inside the repository: pick a WORK_DIR elsewhere")

    if os.path.isdir(a.package):
        game = os.path.abspath(a.package)
        if not os.path.isfile(os.path.join(game, "game.exe.xex")):
            sys.exit("%s has no game.exe.xex: give the LIVE package file or the folder extracted from it" % game)
        print("[1/3] already extracted:", game)
    else:
        game = os.path.join(work, "game")
        print("[1/3] STFS extract ->", game)
        try:
            Stfs(a.package).extract(game)
        except IOError as e:
            if e.errno is not None:      # not the package: the disk is full, or a file can't be written
                raise
            sys.exit("The package is damaged or not complete (%s). Copy it from your Xbox 360 again." % e)

    img_path = os.path.join(work, "unpacked", "game.exe.xex.img")
    os.makedirs(os.path.dirname(img_path), exist_ok=True)
    print("[2/3] XEX unpack ->", img_path)
    subprocess.check_call(xex_command(a.xexunpack, img_path, os.path.join(game, "game.exe.xex")))

    img = open(img_path, "rb").read()
    off, size = find_embedded_assembly(img)
    out = os.path.join(work, "managed", "game.exe")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out + ".part", "wb") as f:      # the builder takes a game.exe that is there for a whole one
        f.write(img[off:off + size])
    os.replace(out + ".part", out)
    print("[3/3] managed assembly @0x%X, %d bytes -> %s" % (off, size, out))


if __name__ == "__main__":
    main()
