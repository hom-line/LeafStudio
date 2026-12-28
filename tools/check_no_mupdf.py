# -*- coding: utf-8 -*-
"""A4 (D46): after a PyInstaller build, prove that no PyMuPDF / MuPDF file went into the package.

    python tools/check_no_mupdf.py <build\\DuplexScanPDFV0.10.1> <dist\\DuplexScanPDFV0.10.1.exe>

Reads PyInstaller's own lists (the Analysis / PYZ / EXE .toc files in the work folder) and the table of
contents inside the EXE (PyInstaller.archive.readers.CArchiveReader); any entry named like fitz, pymupdf or
mupdf fails.  Read only; prints the evidence and exits 1 on a hit or when nothing could be read.
"""
from __future__ import annotations
import re
import sys
from pathlib import Path

PATTERN = re.compile(r'(?i)(^|[\\/._\'"\s(])(fitz|pymupdf|mupdf\w*)([\\/._\'"\s,)]|$)')


def scan_text(path):
    hits = []
    for n, line in enumerate(Path(path).read_text(encoding='utf-8', errors='replace').splitlines(), 1):
        if PATTERN.search(line):
            hits.append('%s:%d: %s' % (Path(path).name, n, line.strip()[:160]))
    return hits


def scan_exe(exe):
    from PyInstaller.archive.readers import CArchiveReader
    reader = CArchiveReader(str(exe))
    names = list(reader.toc.keys()) if isinstance(reader.toc, dict) else [e[-1] for e in reader.toc]
    hits = ['EXE: %s' % n for n in names if PATTERN.search(str(n))]
    return names, hits


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) != 2:
        print(__doc__)
        return 2
    work, exe = Path(argv[0]), Path(argv[1])
    tocs = sorted(work.glob('*.toc'))
    hits = []
    for toc in tocs:
        hits += scan_text(toc)
    names, exe_hits = scan_exe(exe) if exe.exists() else ([], [])
    hits += exe_hits
    print('toc files read: %d (%s)' % (len(tocs), ', '.join(t.name for t in tocs)))
    print('EXE entries read: %d' % len(names))
    for h in hits:
        print('HIT ' + h)
    if not tocs or not names:
        print('NO MUPDF CHECK: FAIL (nothing to read)')
        return 1
    print('NO MUPDF CHECK: %s (%d hits)' % ('PASS' if not hits else 'FAIL', len(hits)))
    return 0 if not hits else 1


if __name__ == '__main__':
    raise SystemExit(main())
