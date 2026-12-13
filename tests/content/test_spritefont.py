import unittest

import _paths  # noqa: F401
from _paths import needs_content, needs_oracle, content_path, ORACLE

import content
from content import oracle, spritefont, texture


@needs_content
class SpriteFonts(unittest.TestCase):
    def test_arial(self):
        x, f, _ = content.load_xnb(content_path("fonts", "Arial.xnb"))
        self.assertIsInstance(f, spritefont.SpriteFont)
        self.assertIsInstance(f.texture, texture.Texture2D)
        self.assertEqual(len(f.glyphs), len(f.characters))
        self.assertEqual(len(f.cropping), len(f.characters))
        self.assertEqual(len(f.kerning), len(f.characters))
        self.assertEqual(f.characters[0], " ")

    @needs_oracle
    def test_metrics_match_pc_build(self):
        for name in ("fonts/Arial", "SpriteFont1_JPN"):
            with self.subTest(name=name):
                x, f, _ = content.load_xnb(content_path(*(name + ".xnb").split("/")))
                ours = f.to_json()
                theirs = oracle.oracle_json(ORACLE, name)["content"]
                for k in ("glyphs", "cropping", "characterMap", "verticalLineSpacing",
                          "horizontalSpacing", "defaultCharacter"):
                    self.assertEqual(ours[k], theirs[k], k)
                self.assertEqual(len(ours["kerning"]), len(theirs["kerning"]))
                for a, b in zip(ours["kerning"], theirs["kerning"]):
                    self.assertEqual((a["x"], a["y"], a["z"]), (b["x"], b["y"], b["z"]))


if __name__ == "__main__":
    unittest.main()
