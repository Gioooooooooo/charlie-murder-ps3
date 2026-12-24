import io
import os
import tempfile
import unittest
from contextlib import redirect_stdout
from unittest import mock

import _paths  # noqa: F401

from tools import extract_package
from tools.stfs_extract import Stfs


class Extract(unittest.TestCase):
    def run_it(self, work, error=None, repo=extract_package.REPO):
        stfs = mock.Mock()
        stfs.return_value.extract.side_effect = error
        with mock.patch.object(extract_package, "Stfs", stfs), mock.patch.object(extract_package, "REPO", repo), \
                mock.patch("sys.argv", ["x", __file__, work, "--xexunpack", "none"]), redirect_stdout(io.StringIO()):
            extract_package.main()

    def test_damaged_package_is_told_in_words(self):
        with tempfile.TemporaryDirectory() as work:
            with self.assertRaisesRegex(SystemExit, "damaged or not complete"):
                self.run_it(work, IOError("SHA-1 mismatch on block 0x1"))
            with self.assertRaises(OSError):      # a full disk is something else
                self.run_it(work, OSError(28, "No space left on device"))

    @unittest.skipUnless(os.name == "nt", "drives")
    def test_builder_on_another_drive(self):
        with tempfile.TemporaryDirectory() as work:
            other = "Q:\\builder" if work[0].upper() != "Q" else "R:\\builder"
            with self.assertRaisesRegex(SystemExit, "damaged"):      # it got as far as the package
                self.run_it(work, IOError("SHA-1 mismatch on block 0x1"), other)

    def test_never_into_the_repository(self):
        with self.assertRaisesRegex(SystemExit, "refusing"):
            self.run_it(os.path.join(extract_package.REPO, "work"))


def entry(name, parent=-1, folder=False):
    return {"name": name, "dir": folder, "consecutive": True, "blocks": 0, "start": 0, "parent": parent, "size": 0}


class Names(unittest.TestCase):
    """the names in a package come from whoever made it: no file may land outside the folder"""

    def extract(self, entries, out):
        stfs = Stfs.__new__(Stfs)      # without a package file
        with mock.patch.object(Stfs, "entries", return_value=entries), redirect_stdout(io.StringIO()):
            stfs.extract(out)

    def test_ordinary_names(self):
        with tempfile.TemporaryDirectory() as d:
            self.extract([entry("Content", folder=True), entry("a b.xnb", 0), entry("Text.de.resources")], d)
            self.assertTrue(os.path.isfile(os.path.join(d, "Content", "a b.xnb")) and os.path.isfile(os.path.join(d, "Text.de.resources")))

    def test_names_that_lead_out(self):
        bad = [[entry("../evil.txt")], [entry("..\\evil.txt")], [entry("..", folder=True), entry("evil.txt", 0)], [entry(".. "), entry("evil.txt", 0)],
               [entry("C:\\evil.txt")], [entry("/evil.txt")], [entry("a.txt:evil")], [entry("")], [entry(".")],
               [entry("a", 1, True), entry("b", 0, True)], [entry("a", 7)], [entry("a", -5)]]      # and parents that are none
        for entries in bad:
            with self.subTest(entries[0]["name"]), tempfile.TemporaryDirectory() as d:
                out = os.path.join(d, "out")
                os.mkdir(out)
                with self.assertRaises(IOError) as e:
                    self.extract(entries, out)
                self.assertIsNone(e.exception.errno)      # so extract_package says that the package is damaged
                self.assertEqual((os.listdir(d), os.listdir(out)), (["out"], []))


if __name__ == "__main__":
    unittest.main()
