# -*- coding: utf-8 -*-
"""S4.0b: make the Leaf icon files (S4_0B_BRANDING_SPEC 3) from the one vector source (app/Dsp.UI/Branding/LeafMark.cs).

    py -3.12 tools/make_leaf_icons.py --tests <DuplexScanPDF.Shell.Tests.exe> [--out app/Shell.Desktop/Assets]

The test program renders leaf-<size>.png (16, 24, 32, 48, 64, 256 px) with Avalonia; this script packs the same PNG
bytes into leaf.ico (PNG-compressed entries, Windows Vista and later) using the standard library only. Nothing is
downloaded. The outputs are committed; T17 checks that they still match the source.
"""
import argparse
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

SIZES = (16, 24, 32, 48, 64, 256)
WATERMARK = 'watermark-leaf.png'   # S4.3c1 (D88 A): the built-in export watermark, 900 px, light blue
PNG_MAGIC = b'\x89PNG\r\n\x1a\n'


def png_size(data):
    if data[:8] != PNG_MAGIC or data[12:16] != b'IHDR':
        raise ValueError('not a PNG')
    return struct.unpack('>II', data[16:24])


def pack_ico(pngs):
    """pngs: list of (size, bytes) -> .ico bytes."""
    header = struct.pack('<HHH', 0, 1, len(pngs))
    offset = 6 + 16 * len(pngs)
    entries, blobs = [], []
    for size, data in pngs:
        w, h = png_size(data)
        if (w, h) != (size, size):
            raise ValueError('leaf-%d.png is %dx%d' % (size, w, h))
        dim = 0 if size >= 256 else size
        entries.append(struct.pack('<BBBBHHII', dim, dim, 0, 0, 1, 32, len(data), offset))
        blobs.append(data)
        offset += len(data)
    return header + b''.join(entries) + b''.join(blobs)


def main(argv=None):
    root = Path(__file__).resolve().parents[1]
    ap = argparse.ArgumentParser()
    ap.add_argument('--tests', required=True)
    ap.add_argument('--out', default=str(root / 'app' / 'Shell.Desktop' / 'Assets'))
    a = ap.parse_args(argv)
    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='leaf_icons_') as tmp:
        r = subprocess.run([str(Path(a.tests).resolve()), '--render-icons', tmp], capture_output=True, timeout=300)
        if r.returncode != 0:
            print(r.stdout.decode('utf-8', 'replace'), r.stderr.decode('utf-8', 'replace'))
            return 1
        pngs = [(s, (Path(tmp) / ('leaf-%d.png' % s)).read_bytes()) for s in SIZES]
        watermark = (Path(tmp) / WATERMARK).read_bytes()
    for s, data in pngs:
        (out / ('leaf-%d.png' % s)).write_bytes(data)
    (out / 'leaf.ico').write_bytes(pack_ico(pngs))
    (out / WATERMARK).write_bytes(watermark)
    print('LEAF ICONS: %s px -> %s' % (', '.join(str(s) for s in SIZES), out))
    return 0


if __name__ == '__main__':
    sys.exit(main())
