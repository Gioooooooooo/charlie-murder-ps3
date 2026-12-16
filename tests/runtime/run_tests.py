#!/usr/bin/env python3
"""
The C runtime (runtime/) with damaged and hostile inputs, built with AddressSanitizer.

    python tests/runtime/run_tests.py [--work DIR]

Needs Python 3.8+ and Visual Studio 2022 (C++ with AddressSanitizer).
"""
import argparse
import pathlib
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[1]
sys.path.insert(0, str(REPO / "tests" / "cil2c"))
import run_tests as cil2c_tests  # noqa: E402


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--work", default=str(HERE / "build"))
    work = pathlib.Path(ap.parse_args().work).resolve()
    work.mkdir(parents=True, exist_ok=True)
    env, cl = cil2c_tests.msvc_env()
    flags = ["/fsanitize=address", "/Zi", f"/Fd{work}\\"]
    objs = cil2c_tests.build_runtime(work, env, cl, flags)
    exe = work / "test_runtime.exe"
    rc, out, err = cil2c_tests.run([cl, "/nologo", "/O2", "/W3", "/std:c11"] + flags + [f"/I{REPO / 'runtime'}", str(HERE / "test_runtime.c")] + objs +
                                   [f"/Fe{exe}", f"/Fo{work}\\"], env=env, cwd=work)
    if rc != 0:
        print(out + err)
        return 1
    # a small limit instead of using up the memory of the PC
    env["ASAN_OPTIONS"] = "allocator_may_return_null=1:max_allocation_size_mb=1024"
    env["TEST_OUT_OF_MEMORY"] = "1"
    return subprocess.run([str(exe)], env=env, cwd=work, timeout=120).returncode


if __name__ == "__main__":
    sys.exit(main())
