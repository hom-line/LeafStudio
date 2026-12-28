# -*- coding: utf-8 -*-
"""S6.82c (spec 7): the AI task manager of Leaf Studio.exe, real, in a test kit's folders of its own.

    python tools/smoke_aimanager.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 90]

The program is started with --aimanager-selftest: the button on the bar, the small window (允許 cannot be pressed at once, nor by
another program; 取消 opens nothing; 允許 is saved), this computer's AI programs listed (only how many is written, no name), resized,
較少詳細資料, nothing read while minimized, closed and opened at its size, one window, the small window on the screen while Leaf
Studio is minimized. The longest UI-thread gap is < 1.5 s. APPDATA, LOCALAPPDATA, DSP_SHELL_DATA, DSP_NOTES_DATA and DSP_AI_HOME
point into a temporary folder: nothing of the user's is read or written; no network. Prints one line starting with "AIMANAGER SELFTEST".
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
    work = Path(tempfile.mkdtemp(prefix='LeafStudio-test-ai-aimanager-'))
    proc = None
    try:
        env_dir = work / 'env'
        folders = {'APPDATA': env_dir / 'roaming', 'LOCALAPPDATA': env_dir / 'local', 'DSP_SHELL_DATA': env_dir / 'shell',
                   'DSP_NOTES_DATA': env_dir / 'notes', 'DSP_AI_HOME': env_dir / 'home'}
        for f in folders.values():
            f.mkdir(parents=True, exist_ok=True)
        env = dict(os.environ, AVALONIA_TELEMETRY_OPTOUT='1', **{k: str(v) for k, v in folders.items()})
        result = work / 'aimanager.json'
        proc = subprocess.run([a.exe, '--aimanager-selftest', str(result)], capture_output=True, timeout=a.seconds + 60, env=env)
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    finally:
        shutil.rmtree(work, ignore_errors=True)
    r['process_exit'] = proc.returncode if proc else None
    (ev / 'aimanager_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    steps = r.get('steps') or []
    passed = sum(1 for s in steps if s.get('pass'))
    ok = bool(r.get('ok')) and passed == len(steps) and len(steps) >= 13
    failed = [s.get('step') for s in steps if not s.get('pass')]
    print('AIMANAGER SELFTEST: %s, %d of %d steps, longest UI gap %s s%s' % (
        'PASS' if ok else 'FAIL', passed, len(steps), r.get('max_ui_gap_s'), '' if ok else ' (' + (r.get('error') or ', '.join(failed)) + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
