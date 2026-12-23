#!/usr/bin/env python3
"""
cil2c differential test runner.

For every tests/cil2c/programs/*.cs and every configuration (release = csc -optimize+,
debug = csc -optimize-):

  1. compile the program with the .NET SDK's C# compiler against the net9.0 reference pack
  2. run it on the real .NET 9 runtime (invariant culture) -> expected stdout + exit code
  3. cil2c: program.dll + cil2c corlib -> program.c
  4. MSVC: cl /O2 program.c + runtime/*.c -> program.exe
  5. run program.exe with a small GC threshold (CIL2C_GC_THRESHOLD, collections happen often)
  6. compare stdout (line endings normalised) and exit code

Usage:
  python tests/cil2c/run_tests.py [-k substring] [--config release|debug|both] [-j N]
                                  [--work DIR] [--gc-threshold BYTES] [--no-build]

Exit status is 0 only if every test passes. Nothing here is downloaded; it needs the
.NET 9 SDK, Python 3.8+ and Visual Studio 2022 (C++ workload) on Windows.
"""
import argparse
import concurrent.futures as cf
import difflib
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import time

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[1]
COMPILER_PROJ = REPO / "compiler" / "Cil2C" / "Cil2C.csproj"
CORLIB_PROJ = REPO / "bcl" / "corlib" / "Cil2C.Corlib.csproj"
RUNTIME = REPO / "runtime"
PROGRAMS = HERE / "programs"

CONFIGS = {"release": ["-optimize+"], "debug": ["-optimize-", "-debug:portable"]}


def run(cmd, cwd=None, env=None, timeout=600, stdin=None):
    p = subprocess.run(cmd, cwd=cwd, env=env, timeout=timeout, capture_output=True, stdin=subprocess.DEVNULL)
    return p.returncode, p.stdout.decode("utf-8", "replace"), p.stderr.decode("utf-8", "replace")


def find_sdk():
    rc, out, _ = run(["dotnet", "--list-sdks"])
    if rc != 0:
        sys.exit("dotnet --list-sdks failed")
    best = None
    for line in out.splitlines():
        m = re.match(r"(\d+)\.(\d+)\.(\d+)\S*\s+\[(.*)\]", line.strip())
        if m and int(m.group(1)) >= 9:
            v = tuple(int(m.group(i)) for i in (1, 2, 3))
            path = pathlib.Path(m.group(4)) / line.split()[0]
            if best is None or v > best[0]:
                best = (v, path)
    if not best:
        sys.exit("no .NET 9+ SDK found")
    sdk = best[1]
    csc = sdk / "Roslyn" / "bincore" / "csc.dll"
    root = sdk.parents[1]
    packs = root / "packs" / "Microsoft.NETCore.App.Ref"
    refdir = None
    for d in sorted(packs.glob("9.*"), key=lambda p: [int(x) if x.isdigit() else 0 for x in p.name.split(".")]):
        if (d / "ref" / "net9.0").is_dir():
            refdir = d / "ref" / "net9.0"
    if not csc.is_file() or refdir is None:
        sys.exit(f"cannot find csc.dll ({csc}) or the net9.0 reference pack under {packs}")
    return csc, refdir


def msvc_env():
    vswhere = pathlib.Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    vcvars = None
    if vswhere.is_file():
        rc, out, _ = run([str(vswhere), "-latest", "-products", "*", "-property", "installationPath"])
        if rc == 0 and out.strip():
            vcvars = pathlib.Path(out.strip().splitlines()[0]) / "VC" / "Auxiliary" / "Build" / "vcvars64.bat"
    if vcvars is None or not vcvars.is_file():
        vcvars = pathlib.Path(r"C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat")
    if not vcvars.is_file():
        sys.exit("vcvars64.bat not found (Visual Studio 2022 with the C++ workload is required)")
    p = subprocess.run(f'cmd /s /c ""{vcvars}" >nul 2>&1 && set"', capture_output=True, shell=True)
    env = {}
    for line in p.stdout.decode("utf-8", "replace").splitlines():
        if "=" in line:
            k, v = line.split("=", 1)
            env[k] = v
    if "INCLUDE" not in env:
        sys.exit("vcvars64.bat did not set up the environment")
    path = env.get("Path") or env.get("PATH") or ""
    cl = shutil.which("cl.exe", path=path)
    if not cl:
        sys.exit("cl.exe not found after vcvars64.bat")
    return env, cl


def build_tools(work):
    for proj, out in ((COMPILER_PROJ, work / "cil2c-bin"), (CORLIB_PROJ, work / "corlib-bin")):
        rc, o, e = run(["dotnet", "build", str(proj), "-c", "Release", "-o", str(out), "-nologo", "-v", "q"])
        if rc != 0:
            print(o + e)
            sys.exit(f"build of {proj.name} failed")
    return work / "cil2c-bin" / "cil2c.dll", work / "corlib-bin" / "Cil2C.Corlib.dll"


def build_runtime(work, env, cl, flags=()):
    obj = work / "runtime-obj"
    obj.mkdir(parents=True, exist_ok=True)
    srcs = sorted(str(p) for p in RUNTIME.rglob("*.c"))
    rc, o, e = run([cl, "/nologo", "/c", "/O2", "/W4", "/WX", "/std:c11", *flags, f"/I{RUNTIME}", f"/Fo{obj}\\"] + srcs, env=env)
    if rc != 0:
        print(o + e)
        sys.exit("runtime does not compile cleanly with MSVC (/W4 /WX)")
    return sorted(str(p) for p in obj.glob("*.obj"))


def norm(s):
    return s.replace("\r\n", "\n")


class Ctx:
    pass


def one(ctx, src, cfg):
    name = src.stem
    d = ctx.work / "tests" / f"{name}.{cfg}"
    if d.exists():
        shutil.rmtree(d, ignore_errors=True)
    d.mkdir(parents=True, exist_ok=True)
    dll = d / f"{name}.dll"
    res = {"test": name, "config": cfg, "status": "FAIL", "stage": "", "detail": "", "times": {}}
    t0 = time.time()

    # 1. C# -> IL
    rsp = d / "csc.rsp"
    # C# 12: C# 13 lowers params calls to `params ReadOnlySpan<T>` overloads over [InlineArray]
    # structs (needs InlineArray + Unsafe intrinsics in cil2c, not done yet; the game is C# 3).
    lines = ["-nologo", "-nostdlib", "-target:exe", "-langversion:12", "-deterministic",
             "-nullable:disable", "-unsafe-", "-warn:0", f'-out:"{dll}"'] + CONFIGS[cfg]
    lines += [f'-r:"{r}"' for r in ctx.refs]
    lines.append(f'"{src}"')
    rsp.write_text("\n".join(lines), encoding="utf-8")
    rc, o, e = run(["dotnet", str(ctx.csc), f"@{rsp}"])
    if rc != 0:
        res.update(stage="csc", detail=(o + e)[-3000:])
        return res
    (d / f"{name}.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {
        "tfm": "net9.0", "framework": {"name": "Microsoft.NETCore.App", "version": "9.0.0"},
        "configProperties": {"System.Globalization.Invariant": True}}}), encoding="utf-8")
    res["times"]["csc"] = round(time.time() - t0, 1)

    # 2. reference run on .NET
    t1 = time.time()
    try:
        rc_ref, out_ref, err_ref = run(["dotnet", "exec", str(dll)], cwd=d, timeout=120)
    except subprocess.TimeoutExpired:
        res.update(stage="dotnet", detail="timeout")
        return res
    (d / "expected.txt").write_text(norm(out_ref), encoding="utf-8", newline="\n")
    res["times"]["dotnet"] = round(time.time() - t1, 1)

    # 3. cil2c
    t2 = time.time()
    cfile = d / f"{name}.c"
    warm = ["--warm-up", "0"] if cfg == "debug" else []      # every method called once before the start: must change nothing
    rc, o, e = run(["dotnet", str(ctx.cil2c), "-o", str(cfile), *warm, str(dll), str(ctx.corlib)], timeout=300)
    if rc != 0:
        res.update(stage="cil2c", detail=(o + e)[-3000:])
        return res
    res["times"]["cil2c"] = round(time.time() - t2, 1)

    # 4. MSVC
    t3 = time.time()
    exe = d / f"{name}.exe"
    rc, o, e = run([ctx.cl, "/nologo", "/O2", "/W3", "/std:c11", f"/I{RUNTIME}", str(cfile)] + ctx.rtobjs +
                   [f"/Fe{exe}", f"/Fo{d}\\", "/link", "/STACK:8388608"], env=ctx.env, cwd=d, timeout=600)
    if rc != 0:
        res.update(stage="cl", detail=(o + e)[-4000:])
        return res
    res["times"]["cl"] = round(time.time() - t3, 1)

    # 5. native run
    t4 = time.time()
    env = dict(os.environ)
    env["CIL2C_GC_THRESHOLD"] = str(ctx.gc_threshold)
    try:
        rc_nat, out_nat, err_nat = run([str(exe)], cwd=d, env=env, timeout=120)
    except subprocess.TimeoutExpired:
        res.update(stage="run", detail="timeout")
        return res
    (d / "actual.txt").write_text(norm(out_nat), encoding="utf-8", newline="\n")
    res["times"]["run"] = round(time.time() - t4, 1)

    # 6. compare
    a, b = norm(out_ref), norm(out_nat)
    rc_ref32, rc_nat32 = rc_ref & 0xFFFFFFFF, rc_nat & 0xFFFFFFFF
    if a == b and rc_ref32 == rc_nat32:
        res.update(status="PASS", stage="", detail=f"{len(a.splitlines())} lines")
    else:
        diff = "".join(list(difflib.unified_diff(a.splitlines(True), b.splitlines(True), "dotnet", "cil2c", n=1))[:40])
        detail = ""
        if rc_ref32 != rc_nat32:
            detail += f"exit code: dotnet {rc_ref32:#x}, cil2c {rc_nat32:#x}\n"
        if err_nat.strip():
            detail += "native stderr: " + err_nat.strip()[-1500:] + "\n"
        res.update(stage="diff", detail=detail + diff)
    return res


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("-k", dest="filter", default="", help="only tests whose name contains this")
    ap.add_argument("--config", default="both", choices=["release", "debug", "both"])
    ap.add_argument("-j", type=int, default=max(2, (os.cpu_count() or 4) // 2))
    ap.add_argument("--work", default=str(HERE / "build"))
    ap.add_argument("--gc-threshold", type=int, default=256 * 1024)
    ap.add_argument("--no-build", action="store_true", help="reuse cil2c/corlib from the work folder")
    args = ap.parse_args()

    ctx = Ctx()
    ctx.work = pathlib.Path(args.work).resolve()
    ctx.work.mkdir(parents=True, exist_ok=True)
    ctx.gc_threshold = args.gc_threshold
    ctx.csc, refdir = find_sdk()
    ctx.refs = sorted(str(p) for p in refdir.glob("*.dll"))
    if args.no_build:
        ctx.cil2c, ctx.corlib = ctx.work / "cil2c-bin" / "cil2c.dll", ctx.work / "corlib-bin" / "Cil2C.Corlib.dll"
    else:
        ctx.cil2c, ctx.corlib = build_tools(ctx.work)
    ctx.env, ctx.cl = msvc_env()
    ctx.rtobjs = build_runtime(ctx.work, ctx.env, ctx.cl)

    tests = sorted(p for p in PROGRAMS.glob("*.cs") if args.filter in p.stem)
    cfgs = ["release", "debug"] if args.config == "both" else [args.config]
    jobs = [(t, c) for t in tests for c in cfgs]
    print(f"cil2c tests: {len(tests)} programs x {len(cfgs)} configs = {len(jobs)} runs (-j{args.j})", flush=True)
    results = []
    with cf.ThreadPoolExecutor(max_workers=args.j) as ex:
        futs = {ex.submit(one, ctx, t, c): (t, c) for t, c in jobs}
        for f in cf.as_completed(futs):
            t, c = futs[f]
            try:
                r = f.result()
            except Exception as e:  # runner bug or timeout
                r = {"test": t.stem, "config": c, "status": "FAIL", "stage": "runner", "detail": repr(e), "times": {}}
            results.append(r)
            print(f"{r['status']:4}  {r['test']:<28} {r['config']:<8} {r['stage'] or r['detail']}", flush=True)

    results.sort(key=lambda r: (r["test"], r["config"]))
    failed = [r for r in results if r["status"] != "PASS"]
    print()
    for r in failed:
        print(f"==== {r['test']} [{r['config']}] failed at {r['stage']}")
        print(r["detail"].rstrip())
        print()
    print("summary:")
    for r in results:
        print(f"  {r['status']:4}  {r['test']:<28} {r['config']:<8} {r['stage'] or r['detail']}")
    passed = len(results) - len(failed)
    print(f"\ncil2c tests: {passed}/{len(results)} passed")
    (ctx.work / "results.json").write_text(json.dumps(results, indent=1), encoding="utf-8")
    return 0 if not failed else 1


if __name__ == "__main__":
    sys.exit(main())
