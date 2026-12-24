import io
import os
import tempfile
import unittest
from contextlib import redirect_stdout
from unittest import mock

import _paths  # noqa: F401

from tools import extract_package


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


if __name__ == "__main__":
    unittest.main()
