# -*- coding: utf-8 -*-
"""S6.50 (spec 6, V6 A): the real Windows recognizer (SAPI) listening to a sound file, scenario dictation-selftest.

    python tools/smoke_dictation.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 120]

Windows' Chinese voice reads two fixed sentences into a WAV file in a temporary folder of the test's own; the program's real recognizer
listens to it (no microphone). Pass: at least half of the sentences' characters come back in order, the recognizer is the Chinese one,
adaptation was turned off (V5 A). Without a Chinese voice or recognizer: NOT_RUN. Nothing of the user's is read or written; no internet.
Prints one line starting with "DICTATION SELFTEST". Exit 0 pass, 1 fail, 3 not run. Automated: AUTOMATED_PASS_ONLY at most.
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
    ap.add_argument('--seconds', type=float, default=120)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix='leaf_dictation_selftest_'))
    try:
        result = work / 'dictation.json'
        try:
            proc = subprocess.run([a.exe, '--dictation-selftest', str(result), str(work / 'work')], capture_output=True, timeout=a.seconds)
            code = proc.returncode
        except subprocess.TimeoutExpired:   # agy650 #8: still written down as a failure
            code = None
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % code}
        r['wav_left'] = bool(r.get('wav_left')) or (work / 'work' / 'dictation.wav').exists()
    finally:
        shutil.rmtree(work, ignore_errors=True)
    r['exit'] = code
    (ev / 'dictation_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    if r.get('not_run') and code == 3 and not r['wav_left']:
        print('DICTATION SELFTEST: NOT_RUN (%s)' % r.get('error'))
        return 3
    ok = bool(r.get('ok')) and code == 0 and not r['wav_left']
    print('DICTATION SELFTEST: %s, %s, matched %s of the sentences, adaptation off %s, %s s%s' % (
        'PASS' if ok else 'FAIL', r.get('engine', '?'), r.get('match'), r.get('adaptation_off'), r.get('seconds'),
        '' if ok else ' (' + (r.get('error') or ('heard: ' + str(r.get('said')))) + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
