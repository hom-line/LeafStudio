# -*- coding: utf-8 -*-
"""S6.83q (Q2 A, Q10 A): the version list (updates.json) for a Portable.zip, without its signature.

    py -3.12 tools/make_update_list.py <Portable.zip> <V1.0.1> <file address> [--data-change]

Writes updates.unsigned.json and updates.tosign.txt beside the zip. The person signs updates.tosign.txt with their own release key
(ECDSA P-256, SHA-256; the key never comes into the repository) and puts the Base64 signature in "signature". Nothing goes online.
"""
from __future__ import annotations

import hashlib
import json
import re
import sys
from pathlib import Path

HEAD = 'leaf-update-v2'   # DuplexScanPDF.Update.UpdateSignature.Head


def signed_text(version, file, size, sha256, data_change):
    return '\n'.join([HEAD, version, file, str(size), sha256, 'data-change' if data_change else 'no-data-change'])


# V1.0.0 (U8 A): Leaf Studio's own address takes the package only from here (AutoUpdater.PackagePath)
RELEASE_PACKAGE = 'https://github.com/hom-line/LeafStudio/releases/download/'


def make(zip_path, version, file, data_change=False):
    zip_path = Path(zip_path)
    if not re.fullmatch(r'V?\d+\.\d+\.\d+', version):
        raise ValueError(f'Not a version: {version}')
    if not file.startswith('https://'):
        raise ValueError('The file address must be https')
    with zip_path.open('rb') as f:
        sha = hashlib.file_digest(f, 'sha256').hexdigest()
    size = zip_path.stat().st_size
    listing = {'version': version, 'file': file, 'size': size, 'sha256': sha, 'dataChange': data_change, 'signature': ''}
    (zip_path.parent / 'updates.unsigned.json').write_text(json.dumps(listing, indent=2) + '\n', encoding='utf-8', newline='\n')
    (zip_path.parent / 'updates.tosign.txt').write_bytes(signed_text(version, file, size, sha, data_change).encode('utf-8'))
    return listing


if __name__ == '__main__':
    args = [a for a in sys.argv[1:] if a != '--data-change']
    if len(args) != 3:
        sys.exit(__doc__)
    print(json.dumps(make(args[0], args[1], args[2], '--data-change' in sys.argv), indent=2))
    if not args[2].startswith(RELEASE_PACKAGE):
        print('WARNING: not under ' + RELEASE_PACKAGE + ': Leaf Studio\'s own update address will refuse this package (U8 A)', file=sys.stderr)
