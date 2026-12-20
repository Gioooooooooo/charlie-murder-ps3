"""Locations of the (private) game content used by the tests.

Run the suite with:  python -m unittest discover -s tests/content -v

Override with the environment variables CM360_CONTENT (the extracted Xbox 360 package's
Content folder) and CM360_ORACLE (the PC build's xnb.js export). Tests that need them are
skipped when they are absent, so the suite runs anywhere. CM360_FULL=1 adds the slow
whole-game checks (every XNB through LZX, every texture against the oracle).
"""
import os
import sys
import unittest

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
if REPO not in sys.path:
    sys.path.insert(0, REPO)

CONTENT = os.environ.get("CM360_CONTENT", os.path.expanduser(r"~\Documents\cm360-work\game\Content"))
ORACLE = os.environ.get("CM360_ORACLE", os.path.expanduser(r"~\Documents\charlie-murder-research\assets\xnb"))
FULL = os.environ.get("CM360_FULL") == "1"


def have_content():
    return os.path.isdir(CONTENT)


def have_oracle():
    return os.path.isdir(ORACLE)


needs_content = unittest.skipUnless(have_content(), "Xbox 360 game content not found (CM360_CONTENT)")
needs_oracle = unittest.skipUnless(have_content() and have_oracle(), "game content or PC oracle not found")
needs_full = unittest.skipUnless(FULL and have_content(), "set CM360_FULL=1 for whole-game checks")


def content_path(*parts):
    return os.path.join(CONTENT, *parts)


def all_xnb():
    out = []
    for dp, _dn, fn in os.walk(CONTENT):
        for f in sorted(fn):
            if f.endswith(".xnb"):
                p = os.path.join(dp, f)
                out.append((p, os.path.relpath(p, CONTENT).replace("\\", "/")))
    return out
