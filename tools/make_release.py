# -*- coding: utf-8 -*-
"""V1c (R4 A): the release files of one version, in an absolute folder outside the repository.

    py -3.12 tools/make_release.py <absolute out folder>

Makes:
- the program folder "Leaf Studio" with .NET inside (make_dist.py --self-contained);
- Leaf-Studio-<V>-Portable.zip (one top folder "Leaf Studio/", as LeafUpdate reads it);
- Leaf-Studio-<V>-Setup.exe (Inno Setup 6, tools/installer/LeafStudio.iss, this user only);
- SHA256SUMS.txt;
- updates.unsigned.json and updates.tosign.txt (make_update_list.py).
The person signs updates.tosign.txt with their own release key; nothing here signs, uploads or goes online, except what
`dotnet publish` restores (the .NET runtime package, R4 A).
"""
from __future__ import annotations

import hashlib
import os
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import make_dist  # noqa: E402
import make_update_list  # noqa: E402

ISCC = Path(os.environ.get('LOCALAPPDATA', '')) / 'Programs' / 'Inno Setup 6' / 'ISCC.exe'
REPO = 'https://github.com/hom-line/LeafStudio'


def make_release(out):
    out = Path(out)
    if not out.is_absolute():
        raise ValueError('Give an absolute folder outside the repository')
    if out.resolve().is_relative_to(ROOT.resolve()):
        raise ValueError('The release folder must be outside the repository')
    if not ISCC.is_file():
        raise ValueError(f'Inno Setup 6 not found: {ISCC}')
    version = make_dist.product_version()          # V1.0.0
    plain = version.lstrip('V')
    out.mkdir(parents=True, exist_ok=True)
    folder = out / 'Leaf Studio'
    make_dist.make_dist(str(folder), self_contained=True)

    portable = out / f'Leaf-Studio-{version}-Portable.zip'
    if portable.exists():
        portable.unlink()
    with zipfile.ZipFile(portable, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for path in sorted(folder.rglob('*')):
            if path.is_file():
                z.write(path, 'Leaf Studio/' + path.relative_to(folder).as_posix())

    setup = out / f'Leaf-Studio-{version}-Setup.exe'
    if setup.exists():
        setup.unlink()
    subprocess.run([str(ISCC), '-Q', f'-DSourceDir={folder}', f'-DAppVersion={plain}', f'-O{out}',
                    str(ROOT / 'tools' / 'installer' / 'LeafStudio.iss')], check=True)
    if not setup.is_file():
        raise ValueError(f'Inno Setup did not make {setup.name}')

    sums = ''.join(f'{hashlib.file_digest(p.open("rb"), "sha256").hexdigest()}  {p.name}\n' for p in (portable, setup))
    (out / 'SHA256SUMS.txt').write_text(sums, encoding='utf-8', newline='\n')
    make_update_list.make(portable, version, f'{REPO}/releases/download/v{plain}/{portable.name}')
    print(f'{out}: {portable.name} {portable.stat().st_size} bytes, {setup.name} {setup.stat().st_size} bytes')


if __name__ == '__main__':
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    try:
        make_release(sys.argv[1])
    except (OSError, ValueError, subprocess.CalledProcessError) as exc:
        sys.exit(f'Leaf release stopped: {exc}')
