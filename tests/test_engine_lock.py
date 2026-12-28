# -*- coding: utf-8 -*-
"""S5.3b (U11 A): tools/engine_lock.py, the engine file-list check that make_dist.py and install_engine.py use.

Moved from tests/test_engine_client_s3.py ComponentTests (they tested engine_component.check(), which moved to
tools/engine_lock.py).  Same inputs and the same checks; synthetic Worker folders only (no real engine, no
%APPDATA%).
"""
import hashlib
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import engine_lock as EL  # noqa: E402


class EngineLockTests(unittest.TestCase):
    def setUp(self):
        self.d = Path(tempfile.mkdtemp())
        self.folder = self.d / 'worker'
        self.folder.mkdir()
        self.pdfium = b'pdfium bytes'
        (self.folder / 'pdfium.dll').write_bytes(self.pdfium)
        (self.folder / 'DspEngine.Worker.exe').write_bytes(b'MZ worker')
        (self.folder / 'data.json').write_bytes(b'{}')
        self.reviewed = mock.patch.object(EL, 'ENGINE_REVIEWED_PDFIUM_SHA256',
                                          frozenset({hashlib.sha256(self.pdfium).hexdigest().upper()}))
        self.reviewed.start()

    def tearDown(self):
        self.reviewed.stop()
        shutil.rmtree(self.d, ignore_errors=True)

    def manifest(self, target=None, **extra):
        files = [{'path': p.name, 'size': p.stat().st_size, 'sha256': hashlib.sha256(p.read_bytes()).hexdigest().upper()}
                 for p in sorted(self.folder.iterdir()) if p.name != EL.MANIFEST_NAME]
        data = dict({'protocol': 2, 'selfContained': True, 'engineVersion': '0.1.0', 'pdfiumVersion': '158.0.8125',
                     'pdfiumSha256': hashlib.sha256(self.pdfium).hexdigest().upper(), 'files': files}, **extra)
        (target or self.folder / EL.MANIFEST_NAME).write_text(json.dumps(data), encoding='utf-8-sig')

    def check(self, **kw):
        return EL.check(self.folder / EL.WORKER_EXE, **kw)

    def test_verified_and_failures(self):
        self.manifest()
        st = self.check()
        self.assertEqual(st.code, EL.ENGINE_VERIFIED, st.detail)
        self.assertFalse(st.pinned)
        self.assertEqual(EL.check(self.d / 'none' / EL.WORKER_EXE).code, EL.ENGINE_NOT_FOUND)
        (self.folder / 'data.json').write_bytes(b'{"x":1}')
        self.assertEqual(self.check().code, EL.ENGINE_HASH_MISMATCH)
        self.manifest()
        (self.folder / 'planted.dll').write_bytes(b'MZ')
        self.assertEqual(self.check().code, EL.ENGINE_FILES_MISSING)
        (self.folder / 'planted.dll').unlink()
        (self.folder / 'notes.txt').write_bytes(b'unlisted data file is ignored')
        self.assertEqual(self.check().code, EL.ENGINE_VERIFIED)
        self.manifest(selfContained=False)
        self.assertEqual(self.check().code, EL.ENGINE_INCOMPATIBLE)
        self.manifest(protocol=3)
        self.assertEqual(self.check().code, EL.ENGINE_INCOMPATIBLE)
        with mock.patch.object(EL, 'ENGINE_REVIEWED_PDFIUM_SHA256', frozenset({'0' * 64})):
            self.manifest()
            self.assertEqual(self.check().code, EL.ENGINE_PDFIUM_NOT_REVIEWED)

    def test_pinned_lock_wins_over_the_manifest_beside_the_worker(self):
        lock = self.d / 'engine.lock.json'
        self.manifest(target=lock)
        (self.folder / 'data.json').write_bytes(b'{"tampered":1}')
        self.manifest()                                   # the folder's own manifest agrees with the tampering
        self.assertEqual(self.check().code, EL.ENGINE_VERIFIED)
        st = self.check(lock_path=lock)
        self.assertEqual(st.code, EL.ENGINE_HASH_MISMATCH)
        self.assertTrue(st.pinned)

    def test_reviewed_pdfium_list_is_the_engine_build(self):
        # the engine half of test_engine_lists_are_separate_from_pdf_studio (Leaf has no PDF Studio, D152)
        self.reviewed.stop()
        try:
            self.assertEqual(EL.ENGINE_REVIEWED_PDFIUM_SHA256,
                             frozenset({'4B0DEC92555D69437BEF0DF37BE630181AB3E83A6823CA264EDE355A4F2EF994'}))
        finally:
            self.reviewed.start()


if __name__ == '__main__':
    unittest.main()
