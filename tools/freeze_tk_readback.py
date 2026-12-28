# -*- coding: utf-8 -*-
"""Freeze the five S5.2a Tk readbacks from the prepared tmp/tk copy.

The existing tests/reference answers are never changed. The new readback folder
must not already exist. All generated working files stay under this worktree.
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TK = ROOT / 'tmp' / 'tk'
OUT = ROOT / 'tests' / 'reference' / 'readback'
NAMES = ('T100', 'T115', 'T116', 'T127', 'T174')
EXPECTED = {
    'T100': {'leaf.dsptr.json', 'tk.dsptr.json'},
    'T115': {'leaf-settings.json', 'tk-readback.txt'},
    'T116': {'leaf-settings.json', 'tk-readback.txt'},
    'T127': {'leaf-sync.json', 'tk-remote.json'},
    'T174': {'leaf-small.png', 'tk-result.json'},
}


def main():
    if OUT.exists():
        print('STOP: tests/reference/readback already exists')
        return 2
    if not (TK / 'tools' / 's41_reference.py').is_file():
        print('STOP: prepared tmp/tk copy is missing')
        return 2
    original = json.loads((ROOT / 'tests' / 'reference' / 'MANIFEST.json').read_text(encoding='utf-8'))
    stamp = datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    stage = ROOT / 'tmp' / ('readback-stage-' + stamp)
    stage.mkdir(parents=True, exist_ok=False)
    dll = ROOT / 'app' / 'Shell.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.dll'
    if not dll.is_file():
        print('STOP: build Shell.Tests Release first')
        return 2
    env = os.environ.copy()
    for key, folder in (('APPDATA', 'appdata'), ('LOCALAPPDATA', 'localappdata'),
                        ('TEMP', 'temp'), ('TMP', 'temp')):
        path = ROOT / 'tmp' / 'readback-env' / folder
        path.mkdir(parents=True, exist_ok=True)
        env[key] = str(path)
    env['LEAF_TK_ROOT'] = str(TK)
    env['PYTHONDONTWRITEBYTECODE'] = '1'
    env['PYTHONPATH'] = r'C:\Users\USER\AppData\Roaming\Python\Python312\site-packages'
    env['DS_REAL_APPDATA'] = env['APPDATA']
    run = subprocess.run(['dotnet', str(dll), '--freeze-tk-readback', str(stage)],
                         cwd=ROOT, env=env, capture_output=True, text=True, timeout=1800)
    print(run.stdout)
    if run.returncode:
        print(run.stderr)
        print('STOP: Shell.Tests failed; stage kept at', stage)
        return 1
    tests = {}
    for name in NAMES:
        folder = stage / name
        found = {p.name for p in folder.iterdir() if p.is_file()} if folder.is_dir() else set()
        if found != EXPECTED[name]:
            print('STOP: unexpected files for', name, found)
            return 2
        tests[name] = {'files': {}}
        for path in sorted(folder.iterdir()):
            data = path.read_bytes()
            tests[name]['files'][path.name] = {'size': len(data), 'sha256': hashlib.sha256(data).hexdigest()}
    tess = subprocess.run([r'C:\Program Files\Tesseract-OCR\tesseract.exe', '--version'],
                          capture_output=True, text=True, timeout=30)
    if tess.returncode:
        print('STOP: Tesseract version unavailable')
        return 2
    manifest = {
        'schema': 'leaf.tk-readback/1',
        'made_utc': datetime.now(timezone.utc).isoformat(),
        'tk_commit': original['tk_commit'],
        'tk_copy_origin': 'tmp/tk prepared from the old program at tests/reference/MANIFEST.json tk_commit',
        'tesseract_version': (tess.stdout or tess.stderr).splitlines()[0],
        'tests': tests,
    }
    (stage / 'MANIFEST.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n',
                                         encoding='utf-8', newline='\n')
    shutil.copytree(stage, OUT)
    print('FROZE', sum(len(t['files']) for t in tests.values()), 'files at', OUT)
    return 0


if __name__ == '__main__':
    sys.exit(main())
