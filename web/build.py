#!/usr/bin/env python3
"""Builds Charlie Murder for a web browser (WebAssembly + WebGL 2): build.py GAME_EXE BUILD [options].

  managed  cil2c, the corlib and the XNA layer (dotnet)       -> BUILD/cil2c, BUILD/bin
  c        the game's CIL to C                                -> BUILD/gen
  wasm     Emscripten: that C, runtime/, xna/native, web/*.c  -> BUILD/site/charlie.wasm, loader.js

With --compiler the first stage is left out and cil2c comes from that folder, as in a release of the PKG builder (builder/bin).
An object is rebuilt when its source, a header it included, or the flags changed. Everything in BUILD comes from
the game: it must stay outside every repository and off public servers. Only loader.js holds nothing of the game: it is
the same for everybody's build, and a website serves it (web/site.py). EMSDK_DIR is the folder with install/ and
emscripten_config (default: Documents/emsdk).
"""
import argparse
import concurrent.futures
import filecmp
import glob
import hashlib
import os
import re
import shutil
import subprocess
import sys
import time

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EMSDK = os.environ.get("EMSDK_DIR", os.path.join(os.path.expanduser("~"), "Documents", "emsdk"))
EMCC = [sys.executable, "-E", os.path.join(EMSDK, "install", "emscripten", "emcc.py")]
ENV = dict(os.environ, EM_CONFIG=os.path.join(EMSDK, "emscripten_config"))

NATIVE = ["runtime/cil_gc.c", "runtime/cil_io.c", "runtime/cil_runtime.c", "runtime/platform/cil_platform.c",
          "xna/native/xna_native.c", "xna/native/xna_crypto.c", "xna/native/monocypher/monocypher.c",
          "xna/native/audio/cmaudio.c", "xna/native/audio/stb_vorbis.c",
          "web/charlie_web.c", "web/net_web.c", "web/cmgfx_web.c", "web/cmaudio_web.c"]
INCLUDES = ["runtime", "xna/native", "xna/native/monocypher", "xna/native/rsx", "xna/native/audio", "web"]
# setjmp/longjmp (the exceptions of the compiled CIL) on WebAssembly's own exception handling;
# no FMA contraction, float results as in .NET; the CIL's integers wrap and its objects alias
BASE = ["-std=gnu11", "-sSUPPORT_LONGJMP=wasm", "-ffp-contract=off", "-fno-strict-aliasing", "-fwrapv", "-w"]
LINK = ["-sSUPPORT_LONGJMP=wasm", "-sENVIRONMENT=worker", "-sALLOW_MEMORY_GROWTH=1", "-sINITIAL_MEMORY=268435456",
        "-sMAXIMUM_MEMORY=2147483648", "-sSTACK_SIZE=8388608", "-sMIN_WEBGL_VERSION=2", "-sMAX_WEBGL_VERSION=2",
        "-sINVOKE_RUN=0", "-sEXIT_RUNTIME=0", "-sFORCE_FILESYSTEM=1",
        "-sEXPORTED_FUNCTIONS=_main", "-sEXPORTED_RUNTIME_METHODS=FS,ENV,callMain,HEAPF64", "--profiling-funcs"]


def tell(line):
    """a line for the CellLink Game Builder's window: a part begins, or how far it is (engine.py there)"""
    if os.environ.get("CELLLINK_PROGRESS"):
        os.write(2, f"##{line}\n".encode())


def run(cmd):
    r = subprocess.run(cmd)
    if r.returncode:
        sys.exit(f"failed: {' '.join(cmd[:3])} ...")


def fresh(obj, src):
    dep = obj + ".d"
    if not (os.path.exists(obj) and os.path.exists(dep)):
        return False
    t = os.path.getmtime(obj)
    text = open(dep, encoding="utf-8", errors="replace").read().replace("\\\n", " ")
    names = re.findall(r"(?:\\ |\S)+", text.split(": ", 1)[1]) if ": " in text else []
    return all(os.path.exists(n) and os.path.getmtime(n) <= t for n in [src] + [n.replace("\\ ", " ") for n in names])


def compile_all(sources, out_dir, flags, jobs):
    out = os.path.join(out_dir, hashlib.sha1(" ".join(flags).encode()).hexdigest()[:10])
    os.makedirs(out, exist_ok=True)
    objs = {s: os.path.join(out, os.path.splitext(os.path.basename(s))[0] + ".o") for s in sources}
    todo = sorted((s for s in sources if not fresh(objs[s], s)), key=os.path.getsize, reverse=True)
    t0, failed, done, total = time.time(), 0, 0, sum(map(os.path.getsize, todo))

    def one(s):
        o = objs[s]
        r = subprocess.run(EMCC + flags + ["-c", s, "-o", o + ".tmp.o", "-MD", "-MF", o + ".d"], capture_output=True, encoding="utf-8", errors="replace", env=ENV)
        if r.returncode == 0:
            os.replace(o + ".tmp.o", o)
        return s, r.returncode, r.stderr

    with concurrent.futures.ThreadPoolExecutor(jobs) as ex:
        for job in concurrent.futures.as_completed([ex.submit(one, s) for s in todo]):
            s, rc, err = job.result()
            done += os.path.getsize(s)
            tell(f" {done} {total}")
            if rc:
                failed += 1
                print(f"FAILED {os.path.basename(s)}\n" + "\n".join([l for l in err.splitlines() if "error" in l][:8] or err.splitlines()[-8:]), flush=True)
    print(f"compiled {len(todo) - failed} of {len(sources)} files in {time.time() - t0:.0f} s" + (f", {failed} FAILED" if failed else ""), flush=True)
    if failed:
        sys.exit(1)
    return [objs[s] for s in sources]


def generate(game, build, compiler):
    """cil2c into a new folder; only files that changed replace the old ones, so that the rest is not compiled again."""
    gen, new = os.path.join(build, "gen"), os.path.join(build, "gen.new")
    os.makedirs(gen, exist_ok=True)
    shutil.rmtree(new, ignore_errors=True)               # of a run that was stopped
    os.makedirs(new)
    cil2c, dlls = ([f"{compiler}/cil2c.exe"], compiler) if compiler else (["dotnet", f"{build}/cil2c/cil2c.dll"], f"{build}/bin")
    run([*cil2c, "-o", f"{new}/game", "--split", "24", "--warm-up", "2000", "--include", "xna_native.h", "--include", "cmaudio.h",
         game, f"{dlls}/Cil2C.Xna.dll", f"{dlls}/Cil2C.Corlib.dll"])
    names = {os.path.basename(p) for p in glob.glob(f"{new}/game*")}
    for old in glob.glob(f"{gen}/game*"):
        if os.path.basename(old) not in names:
            os.remove(old)
    for n in names:
        if not (os.path.exists(f"{gen}/{n}") and filecmp.cmp(f"{new}/{n}", f"{gen}/{n}", shallow=False)):
            os.replace(f"{new}/{n}", f"{gen}/{n}")
    shutil.rmtree(new)


def loader(js):
    """Emscripten's script without the one thing in it that depends on the build: a website serves it for everybody's."""
    js, n = re.subn(r"ptr ?>= ?1024 ?&& ?ptr ?< ?\d+", "false", js)        # a cache for the module's constant strings, by the address where they end
    if n != 1:
        sys.exit(f"the loader has {n} caches for constant strings, not 1: Emscripten has changed")
    return js


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("game", help="the game's CIL assembly (game.exe)")
    ap.add_argument("build", help="output folder, outside the repository")
    ap.add_argument("--stage", default="managed,c,wasm")
    ap.add_argument("--compiler", help="folder with cil2c.exe, Cil2C.Xna.dll and Cil2C.Corlib.dll")
    ap.add_argument("--jobs", type=int, default=3)
    ap.add_argument("--quick", action="store_true", help="link without wasm-opt: for testing changes, the result is slower")
    a = ap.parse_args()
    build = os.path.abspath(a.build).replace("\\", "/")
    d = build
    while True:
        if os.path.exists(os.path.join(d, ".git")):
            sys.exit(f"{build} is inside a repository ({d}): the output holds the game's code")
        if os.path.dirname(d) == d:
            break
        d = os.path.dirname(d)
    stages = a.stage.split(",")
    os.makedirs(build, exist_ok=True)
    if "managed" in stages and not a.compiler:
        for proj, out in (("compiler/Cil2C/Cil2C.csproj", "cil2c"), ("xna/Xna/Cil2C.Xna.csproj", "bin")):
            run(["dotnet", "build", f"{REPO}/{proj}", "-c", "Release", "-o", f"{build}/{out}", "--nologo", "-v", "q", "-clp:ErrorsOnly"])
    if "c" in stages:
        tell('{"t":"part","id":"code"}')
        generate(os.path.abspath(a.game), build, a.compiler and os.path.abspath(a.compiler))
    if "wasm" in stages:
        repo = REPO.replace("\\", "/")
        # no folder of this PC in the module: a player's name can be in it
        inc = [f"-I{repo}/{i}" for i in INCLUDES] + [f"-I{build}/gen", f"-ffile-prefix-map={repo}=/cm", f"-ffile-prefix-map={build}=/cm-build"]
        game = sorted(p.replace("\\", "/") for p in glob.glob(f"{build}/gen/game*.c"))
        tell('{"t":"part","id":"runtime"}')
        objs = compile_all([f"{repo}/{s}" for s in NATIVE], f"{build}/obj", ["-O3"] + BASE + inc, a.jobs)
        tell('{"t":"part","id":"game"}')
        objs += compile_all(game, f"{build}/obj", ["-O2"] + BASE + inc, a.jobs)
        os.makedirs(f"{build}/site", exist_ok=True)
        with open(f"{build}/obj/link.rsp", "w", encoding="utf-8") as f:
            f.write("\n".join('"' + o.replace("\\", "/") + '"' for o in objs))
        tell('{"t":"part","id":"link"}')
        t0 = time.time()
        r = subprocess.run(EMCC + [f"@{build}/obj/link.rsp", "-O1" if a.quick else "-O2", "-o", f"{build}/site/charlie.js"] + LINK, env=ENV)
        if r.returncode:
            sys.exit("link failed")
        with open(f"{build}/site/charlie.js", encoding="utf-8") as f:
            js = loader(f.read())
        with open(f"{build}/site/loader.js", "w", encoding="utf-8", newline="\n") as f:
            f.write(js)
        os.remove(f"{build}/site/charlie.js")
        print(f"linked in {time.time() - t0:.0f} s: {os.path.getsize(build + '/site/charlie.wasm') / 1e6:.1f} MB")


if __name__ == "__main__":
    main()
