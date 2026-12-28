# -*- coding: utf-8 -*-
"""S5.0b: tools/make_manual_kit.py makes a complete, isolated kit (Leaf is not opened)."""
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import make_manual_kit as K  # noqa: E402


class ManualKit(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.kit = Path(cls.tmp.name) / 'kit'
        cls.env, cls.before, cls.hashes = K.make_kit(cls.kit)

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_samples_and_hashes(self):
        samples = self.kit / 'samples'
        for rel in ('scans/front_1.png', 'scans/back_4.png', 'document_8pages.pdf', 'form.pdf', 'photo_page.jpg',
                    'background_object.png'):
            self.assertIn(rel, self.hashes)
            self.assertEqual(K.sha(samples / rel), self.hashes[rel])
        self.assertEqual(len([k for k in self.hashes if k.startswith('scans/')]), 8)
        self.assertEqual(json.loads((samples / 'SHA256.json').read_text(encoding='utf-8')), self.hashes)
        import fitz
        with fitz.open(str(samples / 'document_8pages.pdf')) as doc:
            self.assertEqual(doc.page_count, 8)
        with fitz.open(str(samples / 'form.pdf')) as doc:
            self.assertEqual(sorted(w.field_name for w in doc[0].widgets()), ['Agree', 'Email', 'Name'])

    def test_isolated_environment(self):
        kit = str(self.kit)
        for key in ('APPDATA', 'LOCALAPPDATA', 'DSP_SHELL_DATA', 'DSP_NOTES_DATA', 'DS_REAL_APPDATA', 'TESTNOTES_TEST_PROFILE'):
            self.assertTrue(self.env[key].startswith(kit), key)
            self.assertTrue(Path(self.env[key]).is_dir(), key)
        self.assertNotIn('DSP_UI_LANGUAGE', self.env)          # B4: language follows the system
        self.assertFalse(any((self.kit / 'env' / 'shell').iterdir()))   # no language / theme preset
        bat = (self.kit / 'start_again.bat').read_bytes()
        self.assertIn(b'\r\n', bat)
        self.assertNotIn(b'\n', bat.replace(b'\r\n', b''))
        for key in ('APPDATA', 'DSP_SHELL_DATA', 'DSP_NOTES_DATA'):
            self.assertIn(('set "%s=%s"' % (key, self.env[key])).encode('utf-8'), bat)

    def test_notes_root_and_checklist(self):
        roots = json.loads((self.kit / 'env' / 'notesdata' / 'roots.json').read_text(encoding='utf-8'))
        self.assertEqual(roots['Roots'], [str(self.kit / 'notes')])
        if K.TESTS_EXE.is_file():
            self.assertEqual(len(list((self.kit / 'notes').rglob('*.tnote'))), K.NOTES)
        text = (self.kit / 'CHECKLIST_zh_TW.md').read_text(encoding='utf-8')
        for title, rows in K.CHECKLIST:
            self.assertIn('## ' + title, text)
            for item, _ in rows:
                self.assertIn('| %s |' % item, text)
        for mode in ('①', '②', '③', '④', '⑤', '⑥', '筆記中心', '帳號與同步'):
            self.assertIn(mode, text)

    def test_after_check(self):
        ok, text = K.after_check(self.kit, self.before, self.hashes)
        self.assertTrue(ok, text)
        changed = self.kit / 'samples' / 'form.pdf'
        original = changed.read_bytes()
        try:
            changed.write_bytes(original + b'%changed')
            ok, text = K.after_check(self.kit, self.before, self.hashes)
            self.assertFalse(ok)
            self.assertIn('form.pdf', text)
        finally:
            changed.write_bytes(original)
        fake = {label: dict(files, **{'gone.txt': [1, 1]}) for label, files in self.before.items()}
        if fake:
            ok, text = K.after_check(self.kit, fake, self.hashes)
            self.assertFalse(ok)
            self.assertIn('gone.txt', text)



class KitFullPaths(unittest.TestCase):
    """S6.71 (I1, I4, I5 A): a relative --out still makes full paths; the real folders are Windows' own."""

    def test_relative_out_makes_full_paths(self):
        with tempfile.TemporaryDirectory() as tmp:
            here = os.getcwd()
            os.chdir(tmp)
            try:
                env, _, _ = K.make_kit(Path('evidence') / 'MANUAL' / 'kit')
            finally:
                os.chdir(here)
            kit = Path(tmp) / 'evidence' / 'MANUAL' / 'kit'
            for key in ('APPDATA', 'LOCALAPPDATA', 'DSP_SHELL_DATA', 'DSP_NOTES_DATA'):
                self.assertTrue(os.path.isabs(env[key]), key)
            bat = (kit / 'start_again.bat').read_text(encoding='utf-8')
            self.assertEqual(K.bat_paths_full(bat), [])
            self.assertIn('set "DSP_SHELL_DATA=%s"' % (kit / 'env' / 'shell'), bat)
            self.assertIn('--again "%s"' % kit, bat)

    def test_relative_paths_are_found(self):
        bat = 'set "APPDATA=C:\\x"\nset "DSP_SHELL_DATA=evidence\\kit\\env\\shell"\nset "AVALONIA_TELEMETRY_OPTOUT=1"\n'
        self.assertEqual(K.bat_paths_full(bat), ['DSP_SHELL_DATA'])

    @unittest.skipUnless(os.name == 'nt', 'Windows known folders')
    def test_real_folders_ignore_the_variables(self):
        with tempfile.TemporaryDirectory() as tmp:
            old = {k: os.environ.get(k) for k in ('APPDATA', 'LOCALAPPDATA')}
            os.environ['APPDATA'] = os.environ['LOCALAPPDATA'] = tmp
            try:
                folders = K.real_folders()
            finally:
                for k, v in old.items():
                    if v is None:
                        os.environ.pop(k, None)
                    else:
                        os.environ[k] = v
            self.assertEqual(folders['%LOCALAPPDATA%\\Leaf Studio'], Path(K.known_folder(K.LOCAL_ID)) / 'Leaf Studio')
            self.assertFalse(any(str(p).startswith(tmp) for p in folders.values()))


if __name__ == '__main__':
    unittest.main()
