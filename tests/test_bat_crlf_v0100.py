# -*- coding: utf-8 -*-
"""V0.10.0 M6: every BAT in the project root has CRLF line ends.

cmd.exe reads a batch file in blocks; with LF-only lines a `goto` jumps into the
middle of a line, so commands lose their first letters ('ist' is not recognized,
'rorlevel' ...).  build_DuplexScanPDFV0.9.17.bat was LF-only and failed this way
on the first real build (M6); old BATs in legacy/ are history and not checked."""
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


class BatLineEnds(unittest.TestCase):
    def test_root_bats_are_crlf(self):
        bad = []
        for p in sorted(ROOT.glob('*.bat')):
            data = p.read_bytes()
            lf, crlf = data.count(b'\n'), data.count(b'\r\n')
            if lf != crlf or b'\r\r' in data:
                bad.append((p.name, lf, crlf))
        self.assertEqual(bad, [])


if __name__ == '__main__':
    unittest.main()
