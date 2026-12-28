# -*- coding: utf-8 -*-
"""Tracked .py / .md files never carry a stray tab or carriage return (A5c review follow-up, 2026-11-10).

A Windows path written through an escaping layer can lose its backslash: ``tests\\test_x`` becomes
``tests<TAB>est_x`` and ``reports\\run`` becomes ``reports<CR>un`` (seen three times in A5a / A5c).
Line endings themselves are checked here only for consistency (a file is all LF or all CRLF);
.gitattributes keeps new .py / .md files LF.  BAT files are checked by test_bat_crlf_v0100.
"""
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def tracked(*suffixes):
    out = subprocess.run(['git', 'ls-files', '-z'], cwd=ROOT, capture_output=True, check=True).stdout
    names = [n.decode('utf-8') for n in out.split(b'\0') if n]
    return [n for n in names if n.lower().endswith(suffixes) and (ROOT / n).is_file()]


class ControlChars(unittest.TestCase):
    def test_no_tab_or_lone_cr(self):
        files = tracked('.py', '.md')
        # S5.3b (user 2026-11-30): 100 -> 50.  The repository's Python left (66 files), 87 tracked .py / .md remain;
        # this only guards against an empty scan.
        self.assertGreater(len(files), 50)
        bad = []
        for name in files:
            data = (ROOT / name).read_bytes()
            if b'\t' in data:
                line = data[:data.index(b'\t')].count(b'\n') + 1
                bad.append('%s:%d tab' % (name, line))
            lone = data.replace(b'\r\n', b'').count(b'\r')
            if lone:
                bad.append('%s lone CR x%d' % (name, lone))
            crlf, lf = data.count(b'\r\n'), data.count(b'\n')
            if crlf and crlf != lf:
                bad.append('%s mixed line endings (%d CRLF of %d)' % (name, crlf, lf))
        self.assertEqual(bad, [], 'stray control characters (a lost backslash?)')
        # Checked 2026-11-10: with CHANGELOG_V0.10.1_zh_TW.md as of b7fe406 this FAILs ("…:20 tab").


if __name__ == '__main__':
    unittest.main()
