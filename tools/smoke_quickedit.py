# -*- coding: utf-8 -*-
"""S6.82b (E5 A): the 快速編輯 window of Leaf Studio.exe, real, in a test kit's folders of its own.

    python tools/smoke_quickedit.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 90]

A .py file in a temporary folder is opened with --quickedit-selftest: ready to edit, typed in, Ctrl+S (the version before kept),
a change by another program while not saved is seen, closing with something not saved asks (取消 keeps it, 不儲存 closes it).
The longest UI-thread gap is < 1.5 s. APPDATA, LOCALAPPDATA, DSP_SHELL_DATA, DSP_NOTES_DATA and DSP_AI_HOME point into the
temporary folder: nothing of the user's is read or written; no network. Prints one line starting with "QUICKEDIT SELFTEST".
Exit 0 pass, 1 fail. Driven automatically: AUTOMATED_PASS_ONLY at most.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--seconds', type=float, default=90)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix='leaf_quickedit_selftest_'))
    proc = None
    try:
        env_dir = work / 'env'
        folders = {'APPDATA': env_dir / 'roaming', 'LOCALAPPDATA': env_dir / 'local', 'DSP_SHELL_DATA': env_dir / 'shell',
                   'DSP_NOTES_DATA': env_dir / 'notes', 'DSP_AI_HOME': env_dir / 'home'}
        for f in folders.values():
            f.mkdir(parents=True, exist_ok=True)
        env = dict(os.environ, AVALONIA_TELEMETRY_OPTOUT='1', **{k: str(v) for k, v in folders.items()})
        files = work / 'files'
        files.mkdir()
        target = files / 'hello.py'
        target.write_bytes(b"print('hi')\n")
        result = work / 'quickedit.json'
        proc = subprocess.run([a.exe, '--quickedit-selftest', str(result), str(target)], capture_output=True, timeout=a.seconds + 60, env=env)
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    finally:
        shutil.rmtree(work, ignore_errors=True)
    r['process_exit'] = proc.returncode if proc else None
    (ev / 'quickedit_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    steps = r.get('steps') or []
    passed = sum(1 for s in steps if s.get('pass'))
    ok = bool(r.get('ok')) and passed == len(steps) and len(steps) >= 8
    failed = [s.get('step') for s in steps if not s.get('pass')]
    print('QUICKEDIT SELFTEST: %s, %d of %d steps, longest UI gap %s s%s' % (
        'PASS' if ok else 'FAIL', passed, len(steps), r.get('max_ui_gap_s'), '' if ok else ' (' + (r.get('error') or ', '.join(failed)) + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
