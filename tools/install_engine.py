# -*- coding: utf-8 -*-
"""S3b: install a published DspEngine Worker into engine\\bin and pin it in engine\\engine.lock.json.

    python tools/install_engine.py <DspEngine>\\artifacts\\worker\\<version> [--check]

Local copy only (no network).  The source folder must match its worker.manifest.json
(every file, size and SHA-256, nothing extra) and use a reviewed PDFium; then the files
are copied to engine\\bin (the old engine\\bin is moved to _to_delete\\, never deleted)
and the manifest becomes engine\\engine.lock.json.  --check only verifies an installed copy.
"""
from __future__ import annotations
import argparse
import json
import os
import shutil
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import engine_lock as EC  # noqa: E402  S5.3b (U11 A): was engine_component


def install(source, *, root=ROOT):
    source = Path(source)
    worker = source / EC.WORKER_EXE
    status = EC.check(worker)                     # against the manifest beside it (not pinned)
    if not status.ok:
        raise SystemExit('source not verified: %s %s' % (status.code, status.detail))
    manifest = json.loads((source / EC.MANIFEST_NAME).read_text(encoding='utf-8-sig'))
    bin_dir, lock = root / 'engine' / 'bin', root / 'engine' / 'engine.lock.json'
    if bin_dir.exists():
        # A5: a running Worker (DuplexScanPDF open) keeps files in engine\bin open.  shutil.move then falls back
        # to copy + delete and stops half way, leaving engine\bin incomplete (2026-11-10).  Renaming the folder
        # is all-or-nothing on Windows, so probe with it first and change nothing when it fails.
        probe = bin_dir.with_name('bin.install-probe')
        try:
            os.rename(bin_dir, probe)
        except OSError:
            raise SystemExit('ENGINE_IN_USE: engine\\bin is in use (close DuplexScanPDF and its engine); nothing was changed')
        os.rename(probe, bin_dir)
        old = root / '_to_delete' / ('engine_bin_%s' % time.strftime('%Y%m%d_%H%M%S'))
        old.parent.mkdir(exist_ok=True)
        shutil.move(str(bin_dir), str(old))
        print('previous engine\\bin moved to %s' % old)
    shutil.copytree(source, bin_dir)
    lock.write_text(json.dumps(dict(manifest, schema='dsp.engine-lock/1', installedFrom=str(source)),
                               ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
    pinned = EC.check(bin_dir / EC.WORKER_EXE, lock_path=lock)
    if not pinned.ok:
        raise SystemExit('installed copy not verified: %s %s' % (pinned.code, pinned.detail))
    return pinned


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument('source', nargs='?')
    ap.add_argument('--check', action='store_true')
    a = ap.parse_args(argv)
    if a.check:
        st = EC.check(EC.DEFAULT_WORKER, lock_path=EC.LOCK_PATH)
    elif a.source:
        st = install(a.source)
    else:
        ap.error('source folder or --check')
    print('%s %s engine %s, PDFium %s' % (st.code, st.detail, st.engine_version, st.pdfium_version))
    return 0 if st.ok else 1


if __name__ == '__main__':
    raise SystemExit(main())
