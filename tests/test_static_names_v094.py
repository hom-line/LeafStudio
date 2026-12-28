# -*- coding: utf-8 -*-
"""V0.9.4 self-check: no function uses a name that is defined nowhere.

V0.9.1-V0.9.3 shipped ``inspect.signature(on_insert)`` inside
HandwritingDialog._build: ``on_insert`` only existed in __init__, the NameError
stopped _build half-way and the bottom buttons and 「以我的標準字體插入」 were
never created.  This standard-library check (symtable) finds such names in
every project file without importing it (no Tk / PyMuPDF needed).
"""
import builtins
import symtable
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKIP = {'duplex_scan_pdf_gui_v0_7_6.py'}            # star-import shim
EXTRA = {'__file__', '__name__', '__builtins__', 'WindowsError', '__spec__', '__loader__', '__path__'}


def undefined_names(path):
    src = path.read_text(encoding='utf-8-sig')
    top = symtable.symtable(src, str(path), 'exec')
    module_names = {s.get_name() for s in top.get_symbols() if s.is_assigned() or s.is_imported()
                    or s.is_namespace() or s.is_global()}
    if 'import *' in src:
        return []
    known = module_names | set(dir(builtins)) | EXTRA
    found = []

    def walk(table):
        for child in table.get_children():
            if child.get_type() == 'function':
                for s in child.get_symbols():
                    if s.is_referenced() and s.is_global() and not s.is_declared_global() \
                            and s.get_name() not in known:
                        found.append((child.get_name(), s.get_name(), child.get_lineno()))
            walk(child)
    walk(top)
    return found


class StaticNameTests(unittest.TestCase):
    def test_project_files(self):
        problems = []
        for path in sorted(list(ROOT.glob('*.py')) + list((ROOT / 'tools').glob('*.py'))):
            if path.name in SKIP:
                continue
            for func, name, line in undefined_names(path):
                problems.append('%s:%d %s() uses undefined %r' % (path.name, line, func, name))
        self.assertEqual(problems, [], '\n'.join(problems))

    def test_detects_the_v093_bug(self):
        bad = ROOT / 'tests' / '_static_probe_tmp.py'
        bad.write_text('class D:\n    def __init__(self, on_insert):\n        self._on_insert = on_insert\n'
                       '    def _build(self):\n        return on_insert\n', encoding='utf-8')
        try:
            self.assertEqual([n for _, n, _ in undefined_names(bad)], ['on_insert'])
        finally:
            bad.unlink()


if __name__ == '__main__':
    unittest.main()
