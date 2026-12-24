"""_report.json says that the content is converted, and the builder doesn't convert it again: it must not be there when a file failed"""
import io
import os
import tempfile
import unittest
from contextlib import redirect_stdout

import _paths  # noqa: F401

from tools import convert_content


class Report(unittest.TestCase):
    def test_only_when_all_is_converted(self):
        with tempfile.TemporaryDirectory() as d:
            game, out = os.path.join(d, "game"), os.path.join(d, "out")
            os.makedirs(os.path.join(game, "gfx"))
            os.makedirs(out)
            report, failed, bad = os.path.join(out, "_report.json"), os.path.join(out, "_failed.json"), os.path.join(game, "gfx", "a.xnb")

            def convert():
                with redirect_stdout(io.StringIO()):
                    return convert_content.main(["--game", game, "--out", out, "--jobs", "1"])
            with open(report, "w") as f:      # of an earlier run
                f.write("{}")
            with open(bad, "wb") as f:
                f.write(b"XNBx, and then it was cut off")
            self.assertEqual((convert(), os.path.exists(report), os.path.exists(failed)), (1, False, True))
            os.remove(bad)
            self.assertEqual((convert(), os.path.exists(report), os.path.exists(failed)), (0, True, False))


if __name__ == "__main__":
    unittest.main()
