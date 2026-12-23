#!/usr/bin/env python3
"""Writes the scripts that a website serves for this game: site.py DEST BUILD

  DEST    a folder for start.js, worker.js, files.js, worklet.js and loader.js
  BUILD   output of web/build.py: its loader is the same for everybody's build, and holds nothing of the game

The scripts work with the charlie.wasm of every build with the same list of imports and exports (`needs` in start.js). If that list, or
what is in the shared memory between the scripts and the module, changes, the set gets a new number (SET in serve.py) and a player builds again.
"""
import json
import os
import re
import shutil
import subprocess
import sys

from serve import SET, scripts

# loads the loader far enough to see what it offers, and the module's own lists; prints both and start.js's `needs`
LISTS = """
const fs = require('fs'), vm = require('vm'), [loader, wasm, start] = process.argv.slice(1);
const module = new WebAssembly.Module(fs.readFileSync(wasm)), box = { console, WebAssembly, TextDecoder, URL, performance, setTimeout };
box.self = box.globalThis = box;
box.location = { href: 'http://localhost/loader.js' };
vm.createContext(box);
vm.runInContext(fs.readFileSync(start, 'utf8'), box);
box.Module = { instantiateWasm(offers) {
  console.log(JSON.stringify({ needs: box.CellLinkGames.cm.needs, offers: Object.keys(offers.env),
    imports: WebAssembly.Module.imports(module).map(i => i.module + '.' + i.name), exports: WebAssembly.Module.exports(module).map(e => e.name) }));
  return {};
} };
vm.runInContext(fs.readFileSync(loader, 'utf8'), box);
"""


def problems(build):
    """What keeps these scripts from being published."""
    found, files = [], scripts(build)
    for name, path in files.items():
        with open(path, encoding="utf-8", newline="") as f:
            text = f.read()
        if name == "start.js" and f"'{SET}/'" not in text:
            found.append(f"start.js doesn't ask for the scripts of {SET}")
        # a folder of this PC, the file system's own folder aside; what a website doesn't allow; and a table of one build's addresses
        found += [f"{name} contains {w!r}" for w in re.findall(r"(?<![A-Za-z])[A-Za-z]:[\\/](?!/)|/home/(?!web_user)|Users|\r|\beval\(|new Function|ASM_CONSTS", text)]
    r = subprocess.run(["node", "-e", LISTS, files["loader.js"], os.path.join(build, "site", "charlie.wasm"), files["start.js"]], capture_output=True, text=True)
    if r.returncode:
        return found + ["the loader does not run: " + r.stderr.strip()[-500:]]
    lists = json.loads(r.stdout)
    needs = lists["needs"]
    if sorted(needs["imports"]) != sorted(lists["imports"]):
        found.append("start.js's needs.imports should be " + " ".join(sorted(lists["imports"])))
    more = set(lists["offers"]) ^ {i.split(".", 1)[1] for i in lists["imports"]}
    if more:
        found.append("the loader offers other functions than the module takes: " + " ".join(sorted(more)))
    exports = sorted(set(lists["exports"]) - {"__rodata_start", "__rodata_end"})                    # only for what build.py takes out of the loader
    if sorted(needs["exports"]) != exports:
        found.append("start.js's needs.exports should be " + " ".join(exports))
    return found


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    dest, build = sys.argv[1:]
    found = problems(build)
    if found:
        sys.exit("\n".join(found))
    os.makedirs(dest, exist_ok=True)
    for name, path in scripts(build).items():
        shutil.copyfile(path, os.path.join(dest, name))
    print(f"{SET}: {len(scripts(build))} scripts in {dest}")


if __name__ == "__main__":
    main()
