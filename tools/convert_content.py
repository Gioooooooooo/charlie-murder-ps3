#!/usr/bin/env python3
"""Convert the Xbox 360 content of Charlie Murder for the PS3 port, and verify it.

    python tools/convert_content.py --game <extracted package>/Content --out <dir>
        [--oracle <PC oracle dir>] [--verify] [--png] [--layout auto|linear|swizzle]
        [--only SUBSTRING] [--jobs N]

Per input file (output paths mirror the input tree under --out):

    *.xnb Texture2D   -> <name>.rsxt          RSX texture (see content/rsx.py), all mip levels
    *.xnb SpriteFont  -> <name>.rsxt + <name>.font.json (glyphs, cropping, characters, kerning)
    *.xnb Effect      -> <name>.fx.txt (techniques, passes, constants, microcode disassembly)
                         + <name>.fx.json (summary)
    sfx/*.xwb + *.xsb -> sfx/<bank>.bank.json (wave entries with codec, cue names)
    _report.json      -> per-file results and totals; _failed.json instead if a file failed

Audio for the runtime (docs/AUDIO.md), with --audio-build: every XMA wave decoded by FFmpeg
(--ffmpeg, needs the xma2 decoder) into sfx/<bank>.cmwb (IMA ADPCM or --audio-codec pcm16),
the sound banks into sfx/<bank>.cmsb and the global settings into sfx/<name>.cmgs;
sfx/_audio_report.json has the sizes and counts. --audio-only skips the XNB files.

--verify compares with the PC oracle (one PNG per texture made by xnb.js from the Steam PC
build, plus a JSON per XNB; see content/oracle.py): texture level 0 pixel for pixel, and the
SpriteFont metrics field by field. It also checks that every .rsxt converts back to exactly
the PC-order level bytes (all levels) and that every XNB's reader consumed its whole payload.

No game data is written anywhere but --out.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time
from concurrent.futures import ProcessPoolExecutor

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from content import xnb, texture, spritefont, effect, ucode, rsx, xact, oracle  # noqa: E402


def tell(line):
    """a line for the CellLink Game Builder's window: a part begins, or how far it is (engine.py there)"""
    if os.environ.get("CELLLINK_PROGRESS"):
        os.write(2, f"##{line}\n".encode())


def _rel_noext(rel):
    return os.path.splitext(rel)[0]


def _out_path(out, rel, ext):
    p = os.path.join(out, _rel_noext(rel) + ext)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    return p


def convert_texture(tex, rel, args, res, suffix=""):
    pc_levels = tex.pc_levels()
    rt = rsx.build(tex.format, tex.width, tex.height, pc_levels, args.layout)
    blob = rt.to_bytes()
    with open(_out_path(args.out, rel, suffix + ".rsxt"), "wb") as f:
        f.write(blob)
    res["texture"] = {"format": tex.format_name, "width": tex.width, "height": tex.height,
                      "levels": len(tex.levels), "gcm_format": "0x%02x" % rt.gcm_format,
                      "swizzled": rt.swizzled, "pitch": rt.pitch, "rsxt_bytes": len(blob)}
    if args.png:
        w, h = tex.level_dims(0)
        texture.write_png(_out_path(args.out, rel, suffix + ".png"), w, h,
                          texture.decode_rgba(tex.format, w, h, pc_levels[0]))
    if args.verify:
        back = rsx.to_pc_levels(rsx.parse(blob))
        res["rsx_roundtrip"] = back == [lv[:len(b)] for lv, b in zip(pc_levels, back)] and all(
            len(b) == texture.level_size(tex.format, *tex.level_dims(i)) for i, b in enumerate(back))
        if args.oracle:
            png = os.path.join(args.oracle, _rel_noext(rel) + ".png")
            if os.path.exists(png):
                size, theirs = oracle.load_png_rgba(png)
                if size != tex.level_dims(0):
                    res["oracle"] = {"exact": False, "error": f"size {size} != {tex.level_dims(0)}"}
                else:
                    ours = oracle.texture_oracle_rgba(tex, 0)
                    res["oracle"] = oracle.compare_rgba(size, ours, theirs)
            else:
                res["oracle"] = None


def _font_cmp(ours: dict, theirs: dict):
    bad = []
    for k in ("glyphs", "cropping", "characterMap", "verticalLineSpacing", "horizontalSpacing",
              "defaultCharacter"):
        if ours[k] != theirs.get(k):
            bad.append(k)
    tk = theirs.get("kerning", [])
    if len(tk) != len(ours["kerning"]) or any(
            abs(a["x"] - b["x"]) > 1e-6 or abs(a["y"] - b["y"]) > 1e-6 or abs(a["z"] - b["z"]) > 1e-6
            for a, b in zip(ours["kerning"], tk)):
        bad.append("kerning")
    return bad


def convert_effect(e, rel, args, res):
    lines = []
    summary = {"parameters": [], "techniques": []}
    for p in e.parameters:
        summary["parameters"].append({"name": p.name, "type": p.typedef.describe()})
    lines.append(f"// {rel}: {len(e.parameters)} parameters, {len(e.techniques)} techniques")
    for p in e.parameters:
        lines.append(f"param {p.typedef.describe()} {p.name}")
    n_shaders = 0
    for t in e.techniques:
        tj = {"name": t.name, "passes": []}
        lines.append(f"technique {t.name}")
        for ps in t.passes:
            pj = {"name": ps.name, "shaders": []}
            lines.append(f"  pass {ps.name}")
            for kind, st in ps.shaders():
                if st.data is None:
                    continue
                sh = effect.parse_shader_container(st.data)
                d = ucode.disassemble_bytes(sh.microcode, sh.kind)
                n_shaders += 1
                lines.append(f"    {sh.kind} ({sh.ctab_target}, container 0x{sh.magic:08x}, "
                             f"microcode {len(sh.microcode)} bytes: {d.alu_count} ALU, "
                             f"{d.fetch_count} fetch, {len(d.cf)} CF)")
                for c in sh.constants:
                    lines.append(f"      // {c.describe()}")
                for reg, v in sh.literal_registers().items():
                    if any(v):
                        lines.append(f"      // literal c{reg} = ({', '.join('%g' % x for x in v)})")
                lines += ["    " + ln for ln in d.lines]
                if d.unknown:
                    lines += [f"      // NOTE: {u}" for u in d.unknown]
                pj["shaders"].append({
                    "kind": sh.kind, "target": sh.ctab_target, "microcode_bytes": len(sh.microcode),
                    "alu": d.alu_count, "fetch": d.fetch_count, "cf": len(d.cf),
                    "constants": [c.describe() for c in sh.constants],
                    "literal_base": sh.literal_base, "unknown": d.unknown})
            tj["passes"].append(pj)
        summary["techniques"].append(tj)
    with open(_out_path(args.out, rel, ".fx.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    with open(_out_path(args.out, rel, ".fx.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=1)
    res["effect"] = {"techniques": [t.name for t in e.techniques],
                     "passes": sum(len(t.passes) for t in e.techniques), "shaders": n_shaders,
                     "unknown": sum(len(s["unknown"]) for t in summary["techniques"]
                                    for p in t["passes"] for s in p["shaders"])}


def process_xnb(path, rel, args):
    res = {"file": rel}
    t0 = time.time()
    try:
        x = xnb.read_xnb(path)
        ctx = xnb.ContentContext(x)
        obj, _shared = ctx.read_primary()
        res["type"] = x.primary_type
        res["payload"] = len(x.payload)
        res["fully_consumed"] = ctx.r.pos == len(x.payload)
        if isinstance(obj, texture.Texture2D):
            convert_texture(obj, rel, args, res)
        elif isinstance(obj, spritefont.SpriteFont):
            convert_texture(obj.texture, rel, args, res)
            fj = obj.to_json()
            with open(_out_path(args.out, rel, ".font.json"), "w", encoding="utf-8") as f:
                json.dump(fj, f, ensure_ascii=False)
            res["font"] = {"glyphs": len(obj.glyphs), "line_spacing": obj.line_spacing}
            if args.verify and args.oracle:
                oj = oracle.oracle_json(args.oracle, _rel_noext(rel))
                res["font_oracle"] = None if oj is None else {"mismatched_fields": _font_cmp(fj, oj["content"])}
        elif isinstance(obj, effect.Effect):
            convert_effect(obj, rel, args, res)
        else:
            res["error"] = f"unhandled object {type(obj).__name__}"
    except Exception as ex:  # report and continue
        res["error"] = f"{type(ex).__name__}: {ex}"
    res["seconds"] = round(time.time() - t0, 2)
    return res


def process_audio(sfx_dir, args):
    out = []
    for f in sorted(os.listdir(sfx_dir)):
        if not f.endswith(".xwb"):
            continue
        bank = f[:-4]
        res = {"file": "sfx/" + f}
        try:
            wb = xact.read_wavebank_header(os.path.join(sfx_dir, f))
            j = {"name": wb.name, "big_endian": wb.big_endian, "version": wb.version,
                 "flags": "0x%x" % wb.flags, "streaming": wb.streaming,
                 "entries": [{"index": en.index, "codec": en.format.codec,
                              "channels": en.format.channels, "rate": en.format.rate,
                              "duration_samples": en.duration, "offset": en.offset,
                              "length": en.length, "loop_start": en.loop_start,
                              "loop_length": en.loop_length} for en in wb.entries]}
            size = os.path.getsize(os.path.join(sfx_dir, f))
            res["entries"] = len(wb.entries)
            res["codecs"] = {}
            for en in wb.entries:
                res["codecs"][en.format.codec] = res["codecs"].get(en.format.codec, 0) + 1
            res["data_end_matches_file"] = max(en.offset + en.length for en in wb.entries) == size
            xsb = os.path.join(sfx_dir, bank + ".xsb")
            if os.path.exists(xsb):
                with open(xsb, "rb") as fh:
                    sb = xact.read_soundbank(fh.read())
                j["cues"] = [{"index": c.index, "name": c.name, "kind": c.kind,
                              "track": c.sound.get("track") if c.sound and not c.sound["complex"] else None}
                             for c in sb.cues]
                res["cues"] = len(sb.cues)
                res["simple_cues"] = sum(c.kind == "simple" for c in sb.cues)
            with open(_out_path(args.out, "sfx/" + bank, ".bank.json"), "w", encoding="utf-8") as fh:
                json.dump(j, fh, indent=1)
        except Exception as ex:
            res["error"] = f"{type(ex).__name__}: {ex}"
        out.append(res)
    return out


def _job(a):
    path, rel, args = a
    return process_xnb(path, rel, args)


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True, help="the package's Content folder")
    ap.add_argument("--out", required=True)
    ap.add_argument("--oracle", help="PC oracle folder (xnb.js export of the Steam build)")
    ap.add_argument("--verify", action="store_true")
    ap.add_argument("--png", action="store_true", help="also write level 0 of each texture as PNG")
    ap.add_argument("--layout", default="auto", choices=["auto", "linear", "swizzle"])
    ap.add_argument("--only", help="only files whose relative path contains this")
    ap.add_argument("--jobs", type=int, default=max(1, (os.cpu_count() or 2) - 1))
    ap.add_argument("--no-audio", action="store_true")
    ap.add_argument("--audio-build", action="store_true", help="decode the XMA waves and write the runtime audio banks")
    ap.add_argument("--audio-only", action="store_true", help="only the audio (implies --audio-build)")
    ap.add_argument("--audio-codec", default="ima", choices=["ima", "pcm16"])
    ap.add_argument("--audio-cache", help="folder for decoded waves (reused by later runs)")
    ap.add_argument("--ffmpeg", default=os.environ.get("FFMPEG", "ffmpeg"), help="FFmpeg with the xma2 decoder")
    args = ap.parse_args(argv)
    os.makedirs(args.out, exist_ok=True)
    done, failed = os.path.join(args.out, "_report.json"), os.path.join(args.out, "_failed.json")
    if not args.audio_only and os.path.exists(done):      # it says that everything is converted, also to the builder
        os.remove(done)
    if args.audio_only or args.audio_build:
        from content import audio_banks
        sfx = os.path.join(args.game, "sfx")
        rep = audio_banks.build_all(sfx, os.path.join(args.out, "sfx"), ffmpeg=args.ffmpeg, codec=args.audio_codec,
                                    jobs=args.jobs, cache_dir=args.audio_cache,
                                    progress=lambda done, total: tell(f" {done} {total}"))
        with open(os.path.join(args.out, "sfx", "_audio_report.json"), "w", encoding="utf-8") as f:
            json.dump(rep, f, indent=1)
        if args.audio_only:
            return 0
    jobs = []
    for dp, _dn, fn in os.walk(args.game):
        for f in sorted(fn):
            if f.endswith(".xnb"):
                p = os.path.join(dp, f)
                rel = os.path.relpath(p, args.game).replace("\\", "/")
                if args.only and args.only not in rel:
                    continue
                jobs.append((p, rel, args))
    jobs.sort(key=lambda j: -os.path.getsize(j[0]))  # big files first
    t0 = time.time()
    results = []
    tell('{"t":"part","id":"convert"}')
    if args.jobs > 1 and len(jobs) > 1:
        with ProcessPoolExecutor(args.jobs) as ex:
            for r in ex.map(_job, jobs, chunksize=1):
                results.append(r)
                tell(f" {len(results)} {len(jobs)}")
                print(json.dumps(r), flush=True)
    else:
        for j in jobs:
            r = _job(j)
            results.append(r)
            print(json.dumps(r), flush=True)
    results.sort(key=lambda r: r["file"])
    audio = []
    sfx = os.path.join(args.game, "sfx")
    if not args.no_audio and os.path.isdir(sfx) and not args.only:
        audio = process_audio(sfx, args)
    tot = {"xnb": len(results), "errors": sum("error" in r for r in results + audio),
           "fully_consumed": sum(bool(r.get("fully_consumed")) for r in results),
           "textures": sum("texture" in r for r in results),
           "effects": sum("effect" in r for r in results),
           "fonts": sum("font" in r for r in results),
           "seconds": round(time.time() - t0, 1)}
    if args.verify:
        tex = [r for r in results if "texture" in r]
        tot["rsx_roundtrip_ok"] = sum(bool(r.get("rsx_roundtrip")) for r in tex)
        with_or = [r for r in tex if r.get("oracle")]
        tot["oracle_compared"] = len(with_or)
        tot["oracle_exact"] = sum(bool(r["oracle"].get("exact")) for r in with_or)
        tot["oracle_missing"] = sum(r.get("oracle") is None for r in tex)
        tot["oracle_pixels"] = sum(r["oracle"].get("pixels", 0) for r in with_or)
        tot["oracle_diff_pixels"] = sum(r["oracle"].get("diff_pixels", 0) for r in with_or)
        fo = [r for r in results if r.get("font_oracle")]
        tot["font_oracle_ok"] = sum(not r["font_oracle"]["mismatched_fields"] for r in fo)
        tot["font_oracle_compared"] = len(fo)
    tot["audio_banks"] = len(audio)
    report = {"totals": tot, "files": results, "audio": audio}
    if os.path.exists(failed):
        os.remove(failed)
    with open(failed if tot["errors"] else done, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=1)
    print("TOTALS", json.dumps(tot))
    return 0 if tot["errors"] == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
