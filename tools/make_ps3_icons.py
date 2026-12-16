#!/usr/bin/env python3
"""Create PS3-specific icon assets for the Charlie Murder PS3 port.

Produces:
  1. A modified gfx/text.rsxt with PS3 button icons replacing Xbox button icons
  2. ICON0.PNG (320x176) for the XMB game icon
  3. PIC0.PNG (1000x560) for the game info background

The PS3 sprite sheet is a 1024x1856 PNG (the game's text texture extended with PS3 button
icons in the bottom 128 rows, found in the game's files).  The Xbox text texture from
text.xnb is 1024x1728.

The script decodes text.xnb, composites PS3 button art over the Xbox button positions, then
re-encodes as an uncompressed A8R8G8B8 RSX texture (.rsxt) that replaces the DXT5 one from
convert_content.py.

Usage:
    python tools/make_ps3_icons.py \\
        --game <extracted package dir>  \\
        --ps3-sheet <1024x1856 PNG with PS3 buttons in bottom rows> \\
        --content-out <content-out/ps3 dir> \\
        --out <output dir for ICON0/PIC0>
"""
from __future__ import annotations

import argparse
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from PIL import Image
from content import xnb, texture, rsx

# Xbox icon positions in text.xnb (1024x1728), measured from the extracted texture.
# Row 0 (y~0-44): d-pad variants, LT, RT, (and partial LB/RB at far right)
# Row 1 (y~44-100): small bumper arrows, then back/start, X, Y, A, B buttons
XBOX = {
    "dpad_neutral": (516,  3, 50, 41),
    "dpad_left":    (578,  8, 61, 36),
    "dpad_up":      (645,  2, 50, 42),
    "dpad_right":   (705,  9, 61, 35),
    "lt":           (775,  3, 41, 41),
    "rt":           (837,  3, 43, 41),
    # row 1
    "back":         (514, 44, 62, 56),
    "start":        (577, 44, 62, 56),
    "x_btn":        (640, 44, 63, 56),
    "y_btn":        (706, 44, 61, 56),
    "a_btn":        (770, 44, 60, 56),
    "b_btn":        (834, 44, 60, 56),
}

# PS3 icon positions in the extended sprite sheet (bottom 128 rows, y >= 1728).
# Row 0: Cross, Circle, Square, Triangle, D-pad up/left/down/right
# Row 1: L3, R3, L2, R2, L1, R1, Share, Options
PS3 = {
    "cross":     (4,   1734, 54, 52),
    "circle":    (69,  1733, 53, 54),
    "square":    (132, 1733, 54, 53),
    "triangle":  (196, 1733, 55, 54),
    "dpad_up":   (262, 1737, 51, 46),
    "dpad_left": (326, 1737, 51, 46),
    "dpad_down": (390, 1737, 51, 46),
    "dpad_right":(454, 1737, 51, 46),
    "l3":        (2,   1796, 58, 55),
    "r3":        (66,  1795, 58, 58),
    "l2":        (132, 1795, 55, 58),
    "r2":        (194, 1795, 59, 57),
    "l1":        (260, 1799, 54, 50),
    "r1":        (325, 1802, 53, 44),
    "share":     (396, 1792, 40, 64),
    "options":   (449, 1792, 63, 64),
}

# Xbox -> PS3 icon mapping
BUTTON_MAP = {
    "x_btn":        "square",
    "y_btn":        "triangle",
    "a_btn":        "cross",
    "b_btn":        "circle",
    "lt":           "l2",
    "rt":           "r2",
    "back":         "share",
    "start":        "options",
    "dpad_neutral": "dpad_up",      # neutral d-pad -> up (closest match)
    "dpad_left":    "dpad_left",
    "dpad_up":      "dpad_up",
    "dpad_right":   "dpad_right",
}


def paste_icon(dst: Image.Image, dst_box: tuple, src: Image.Image, src_box: tuple):
    """Copy a PS3 icon from src onto dst, resizing to fit dst_box."""
    sx, sy, sw, sh = src_box
    dx, dy, dw, dh = dst_box
    icon = src.crop((sx, sy, sx + sw, sy + sh)).convert("RGBA")
    if (sw, sh) != (dw, dh):
        icon = icon.resize((dw, dh), Image.LANCZOS)
    clear = Image.new("RGBA", (dw, dh), (0, 0, 0, 0))
    dst.paste(clear, (dx, dy))
    dst.paste(icon, (dx, dy), icon)


def swap_buttons(text_img: Image.Image, ps3_sheet: Image.Image) -> Image.Image:
    """Replace Xbox button icons in text_img with PS3 equivalents from ps3_sheet."""
    result = text_img.copy().convert("RGBA")

    for xbox_name, ps3_name in BUTTON_MAP.items():
        if xbox_name not in XBOX or ps3_name not in PS3:
            print(f"  SKIP: {xbox_name} -> {ps3_name} (missing)")
            continue
        paste_icon(result, XBOX[xbox_name], ps3_sheet, PS3[ps3_name])
        print(f"  {xbox_name} -> {ps3_name}")

    return result


def make_icon0(game_dir: str, out_dir: str):
    """Create ICON0.PNG (320x176) from the game's OfferBanner."""
    banner_path = os.path.join(game_dir, "OfferBanner.png")
    result = Image.new("RGBA", (320, 176), (20, 10, 10, 255))
    if os.path.exists(banner_path):
        banner = Image.open(banner_path).convert("RGBA")
        scale = 320 / banner.width
        bh = int(banner.height * scale)
        banner = banner.resize((320, bh), Image.LANCZOS)
        result.paste(banner, (0, (176 - bh) // 2), banner)
    out_path = os.path.join(out_dir, "ICON0.PNG")
    result.convert("RGB").save(out_path)
    print(f"  ICON0.PNG: {out_path}")


def make_pic0(game_dir: str, out_dir: str):
    """Create PIC0.PNG (1000x560) from the game's OfferBanner."""
    banner_path = os.path.join(game_dir, "OfferBanner.png")
    result = Image.new("RGBA", (1000, 560), (20, 10, 10, 255))
    if os.path.exists(banner_path):
        banner = Image.open(banner_path).convert("RGBA")
        scale = 800 / banner.width
        bh = int(banner.height * scale)
        banner = banner.resize((800, bh), Image.LANCZOS)
        result.paste(banner, (100, (560 - bh) // 2), banner)
    out_path = os.path.join(out_dir, "PIC0.PNG")
    result.convert("RGB").save(out_path)
    print(f"  PIC0.PNG: {out_path}")


def main():
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--game", required=True, help="Extracted game package dir")
    p.add_argument("--ps3-sheet", required=True,
                   help="1024x1856 PNG with PS3 button icons in bottom 128 rows")
    p.add_argument("--content-out", required=True,
                   help="Content output dir (content-out/ps3); gfx/text.rsxt is replaced")
    p.add_argument("--out", required=True, help="Output dir for ICON0.PNG, PIC0.PNG")
    p.add_argument("--png", action="store_true", help="Save debug PNGs")
    args = p.parse_args()

    xnb_path = os.path.join(args.game, "Content", "gfx", "text.xnb")

    # 1. Load and decode the original text texture
    print(f"Loading {xnb_path}")
    xf = xnb.read_xnb(xnb_path)
    ctx = xnb.ContentContext(xf)
    result = ctx.read_primary()
    tex = result[0] if isinstance(result, tuple) else result
    print(f"  {tex.width}x{tex.height} {tex.format_name}, {len(tex.levels)} level(s)")
    levels = tex.pc_levels()
    rgba = texture.decode_rgba(tex.format, tex.width, tex.height, levels[0])
    text_img = Image.frombytes("RGBA", (tex.width, tex.height), rgba)

    # 2. Load PS3 sprite sheet
    print(f"Loading PS3 sprite sheet: {args.ps3_sheet}")
    ps3_sheet = Image.open(args.ps3_sheet).convert("RGBA")
    print(f"  {ps3_sheet.width}x{ps3_sheet.height}")

    # 3. Swap Xbox icons with PS3 icons
    print("Swapping button icons...")
    modified = swap_buttons(text_img, ps3_sheet)

    if args.png:
        os.makedirs(args.out, exist_ok=True)
        modified.save(os.path.join(args.out, "text_ps3_debug.png"))
        modified.crop((420, 0, 920, 100)).save(os.path.join(args.out, "text_ps3_icons.png"))
        text_img.crop((420, 0, 920, 100)).save(os.path.join(args.out, "text_xbox_icons.png"))
        print(f"  debug PNGs in {args.out}")

    # 4. Re-encode as uncompressed A8R8G8B8 RSX texture (format 0 = Color)
    print("Encoding RSX texture (A8R8G8B8)...")
    rgba_bytes = modified.tobytes()
    rt = rsx.build(0, tex.width, tex.height, [rgba_bytes], "auto")
    blob = rt.to_bytes()
    rsxt_path = os.path.join(args.content_out, "gfx", "text.rsxt")
    os.makedirs(os.path.dirname(rsxt_path), exist_ok=True)
    with open(rsxt_path, "wb") as f:
        f.write(blob)
    print(f"  {rsxt_path} ({len(blob):,} bytes, was DXT5 ~{len(levels[0]):,})")

    # 5. Create XMB icons
    print("Creating XMB icons...")
    os.makedirs(args.out, exist_ok=True)
    make_icon0(args.game, args.out)
    make_pic0(args.game, args.out)

    print("Done!")


if __name__ == "__main__":
    main()
