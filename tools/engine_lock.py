# -*- coding: utf-8 -*-
"""S5.3b (U11 A): verify a DspEngine Worker folder against its file list (test and release tool).

Moved here from the retired ``engine_component.py`` (its ``check()``), with no imports of the retired Python
(``dsp_core``, ``worker_ipc``).  Leaf itself checks the engine with DspEngine's own ``EngineLock`` (engine\\bin);
this copy is for ``tools\\make_dist.py`` and ``tools\\install_engine.py``.  Behaviour is the same as
``engine_component.check()`` except that the Worker path is always given (the Tk version's ``locate()``, which read
``%APPDATA%\\DuplexScanPDF\\engine.json``, is not here) and nothing is cached.

What is checked (every file of the Worker folder, fail closed):

* the expected file list: ``engine/engine.lock.json`` for the installed copy in ``engine\\bin`` (or ``lock_path``);
  for any other location the ``worker.manifest.json`` that the engine's publish step wrote beside the Worker
  (not pinned: reported as such)
* every listed file present with its size and SHA-256; no extra ``.exe`` / ``.dll`` in the folder
* ``pdfium.dll`` is one of ``ENGINE_REVIEWED_PDFIUM_SHA256``
* protocol 2 and a self-contained build
"""
from __future__ import annotations

import hashlib
import json
import os
from dataclasses import dataclass, field
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOCK_PATH = ROOT / 'engine' / 'engine.lock.json'
DEFAULT_WORKER = ROOT / 'engine' / 'bin' / 'DspEngine.Worker.exe'
WORKER_EXE = 'DspEngine.Worker.exe'
MANIFEST_NAME = 'worker.manifest.json'
PROTOCOL = 2
# PDFium binaries reviewed for the engine (upper-case SHA-256)
ENGINE_REVIEWED_PDFIUM_SHA256 = frozenset({
    '4B0DEC92555D69437BEF0DF37BE630181AB3E83A6823CA264EDE355A4F2EF994',   # PDFium 158.0.8125 win-x64 (D20)
})

ENGINE_NOT_FOUND = 'ENGINE_NOT_FOUND'
ENGINE_FILES_MISSING = 'ENGINE_FILES_MISSING'
ENGINE_HASH_MISMATCH = 'ENGINE_HASH_MISMATCH'
ENGINE_PDFIUM_NOT_REVIEWED = 'ENGINE_PDFIUM_NOT_REVIEWED'
ENGINE_INCOMPATIBLE = 'ENGINE_INCOMPATIBLE'
ENGINE_VERIFIED = 'ENGINE_VERIFIED'

MESSAGES_ZH = {
    ENGINE_NOT_FOUND: '找不到 DuplexScanPDF 引擎（DspEngine.Worker.exe）。',
    ENGINE_FILES_MISSING: '引擎資料夾缺少必要檔案，或多了不明的程式檔，為安全起見不啟動。',
    ENGINE_HASH_MISMATCH: '引擎檔案和核准清單不符（可能損毀或被改動），為安全起見不啟動。',
    ENGINE_PDFIUM_NOT_REVIEWED: '引擎的 pdfium.dll 不在已審查的清單內，為安全起見不啟動。',
    ENGINE_INCOMPATIBLE: '這個引擎版本和 DuplexScanPDF 不相容（協定或建置方式不同），不啟動。',
    ENGINE_VERIFIED: '引擎檔案已核對。',
}


@dataclass
class EngineStatus:
    code: str
    worker: str = ''
    detail: str = ''
    pinned: bool = False                  # True: checked against engine/engine.lock.json (or lock_path)
    engine_version: str = ''
    pdfium_version: str = ''
    pdfium_sha256: str = ''
    files: int = 0
    extra: dict = field(default_factory=dict)

    @property
    def ok(self):
        return self.code == ENGINE_VERIFIED


def sha256_file(path):
    """Upper-case SHA-256 of a file (worker_ipc._sha256_file)."""
    h = hashlib.sha256()
    with open(path, 'rb') as fp:
        for block in iter(lambda: fp.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest().upper()


def _read_json(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def _is_default(worker):
    try:
        return Path(worker).resolve() == DEFAULT_WORKER.resolve()
    except OSError:
        return False


def check(worker, *, lock_path=None):
    """-> EngineStatus of the Worker at ``worker``.  Pinned (checked against ``lock_path``, else
    ``engine/engine.lock.json``) when ``lock_path`` is given or ``worker`` is ``engine\\bin``'s; otherwise
    against the ``worker.manifest.json`` beside it."""
    worker = Path(worker)
    if worker.name != WORKER_EXE or not worker.is_file():
        return EngineStatus(ENGINE_NOT_FOUND, str(worker))
    folder = worker.parent
    pinned = _is_default(worker) if lock_path is None else True
    try:
        return _check(worker, folder, pinned, Path(lock_path) if lock_path else LOCK_PATH)
    except OSError as exc:
        return EngineStatus(ENGINE_FILES_MISSING, str(worker), str(exc), pinned)


def _check(worker, folder, pinned, lock_path):
    source = lock_path if pinned else folder / MANIFEST_NAME
    try:
        expected = _read_json(source)
    except (OSError, ValueError) as exc:
        return EngineStatus(ENGINE_FILES_MISSING if not pinned else ENGINE_INCOMPATIBLE, str(worker),
                            '%s: %s' % (source.name, exc), pinned)
    st = EngineStatus(ENGINE_VERIFIED, str(worker), str(source), pinned, str(expected.get('engineVersion', '')),
                      str(expected.get('pdfiumVersion', '')), str(expected.get('pdfiumSha256', '')).upper())
    if expected.get('protocol') != PROTOCOL or not expected.get('selfContained'):
        st.code, st.detail = ENGINE_INCOMPATIBLE, 'protocol %s, selfContained %s' % (expected.get('protocol'),
                                                                                   expected.get('selfContained'))
        return st
    files = {str(f.get('path', '')).replace('\\', '/'): f for f in expected.get('files') or []}
    st.files = len(files)
    if WORKER_EXE not in files or 'pdfium.dll' not in files:
        st.code, st.detail = ENGINE_FILES_MISSING, 'list has no Worker / pdfium.dll'
        return st
    present = {str(p.relative_to(folder)).replace(os.sep, '/') for p in folder.rglob('*') if p.is_file()}
    missing = sorted(set(files) - present)
    unknown = sorted(p for p in present - set(files) if p.lower().endswith(('.exe', '.dll')))
    if missing or unknown:
        st.code, st.detail = ENGINE_FILES_MISSING, 'missing %s; unlisted programs %s' % (missing[:3], unknown[:3])
        return st
    for rel, f in files.items():
        p = folder / rel
        if p.stat().st_size != f.get('size') or sha256_file(p) != str(f.get('sha256', '')).upper():
            st.code, st.detail = ENGINE_HASH_MISMATCH, rel
            return st
    pdfium = str(files['pdfium.dll'].get('sha256', '')).upper()
    if pdfium not in ENGINE_REVIEWED_PDFIUM_SHA256 or st.pdfium_sha256 != pdfium:
        st.code, st.detail = ENGINE_PDFIUM_NOT_REVIEWED, pdfium[:16]
        return st
    st.detail = '%s (%d files)' % ('engine.lock.json' if pinned else MANIFEST_NAME + ' (not pinned)', len(files))
    return st


def message_zh(code):
    return MESSAGES_ZH.get(code, code)
