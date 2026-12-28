# -*- coding: utf-8 -*-
"""S6.82 (K2, K8 A): the window dock with two real windows of Leaf Studio.exe, scenario dock-selftest.

    python tools/smoke_dock.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 60]

"Leaf" docks beside "the other program" (both are windows of the test itself; no other program is started): side by side, follows when
the other is made narrower, goes back when undocked, both go back when nothing was changed, the dock ends when the other is maximized
or closed. The longest UI-thread gap is < 1.5 s. Nothing of the user's is read or written; no network. Prints one line starting with
"DOCK SELFTEST". Exit 0 pass, 1 fail. The windows are driven automatically: AUTOMATED_PASS_ONLY at most.
"""
import argparse
import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--seconds', type=float, default=60)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix='leaf_dock_selftest_'))
    try:
        result = work / 'dock.json'
        proc = subprocess.run([a.exe, '--dock-selftest', str(result)], capture_output=True, timeout=a.seconds + 60)
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    finally:
        shutil.rmtree(work, ignore_errors=True)
    r['process_exit'] = proc.returncode
    (ev / 'dock_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    steps = r.get('steps') or []
    passed = sum(1 for s in steps if s.get('pass'))
    ok = bool(r.get('ok')) and proc.returncode == 0 and passed == len(steps) and len(steps) >= 11
    failed = [s.get('step') for s in steps if not s.get('pass')]
    print('DOCK SELFTEST: %s, %d of %d steps, longest UI gap %s s%s' % (
        'PASS' if ok else 'FAIL', passed, len(steps), r.get('max_ui_gap_s'), '' if ok else ' (' + (r.get('error') or ', '.join(failed)) + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
