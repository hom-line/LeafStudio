# -*- coding: utf-8 -*-
"""S4.0 A3: the real Leaf Studio.exe window (S6.20; was DuplexScanPDF.exe), scenario shell-tour, 5 runs (CLAUDE.md rule 6 / section 3: same
script, same PC, median of 5). Each run gets its own throw-away notes folder (synthetic notes made by
DuplexScanPDF.Shell.Tests --make-notes), notes data folder and shell settings folder, so nothing of the user's is
read or written.

    python tools/smoke_shell.py --exe "<Leaf Studio.exe>" --tests <DuplexScanPDF.Shell.Tests.exe> --evidence <dir>
                                [--runs 5] [--notes 216] [--seconds 60]

Pass: every run ok (all 14 pages visited (S4.8a adds restore; S4.13a, D169, history and help; S6.9 W1, projects; S6.21 E1, explorer; S6.61, workbench), notes loaded, built-in algorithms reported and no fake Python launch), every run's longest UI-thread
gap < 1.5 s, the notes page loaded all notes. Prints one line starting with "SHELL SMOKE". Exit 0 pass, 1 fail.
S4.0b: runs 1-3 keep the start-up animation on, the others set DSP_SHELL_SPLASH=0; how long it was shown is recorded
(splash_ms), with no limit of its own (the gap limit covers it).
The window is driven automatically: AUTOMATED_PASS_ONLY at most.
"""
import argparse
import json
import os
import shutil
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path

GAP_LIMIT = 1.5


SPLASH_RUNS = 3


def one_run(exe, tests, work, index, notes_count, seconds):
    run_dir = work / ('run%d' % index)
    notes, data, shell = run_dir / 'notes', run_dir / 'notesdata', run_dir / 'shell'
    for d in (data, shell):
        d.mkdir(parents=True)
    made = subprocess.run([str(tests), '--make-notes', str(notes), '--count', str(notes_count)],
                          capture_output=True, timeout=300)
    if made.returncode != 0:
        return {'ok': False, 'error': 'make-notes failed: ' + made.stderr.decode('utf-8', 'replace')[:300]}
    (data / 'roots.json').write_text(json.dumps({'Version': 1, 'Roots': [str(notes)]}), encoding='utf-8')
    # S4.13a: the shell's records live in DSP_SHELL_DATA; the first-launch notice is accepted beforehand (a modal
    # notice is T111's subject, not the tour's)
    (shell / 'community_preferences.json').write_text(json.dumps(
        {'accepted_notice_version': 'draft-0.7.6-1', 'accepted_notice_utc': '2026-11-20T00:00:00+00:00'}), encoding='utf-8')
    result = run_dir / 'smoke.json'
    marker = run_dir / 'python-launches.log'
    fake = run_dir / 'fake-python.cmd'
    fake.write_bytes(b'@echo off\r\necho called>>"%LEAF_PYTHON_MARKER%"\r\nexit /b 1\r\n')
    env = dict(os.environ, DSP_NOTES_DATA=str(data), DSP_SHELL_DATA=str(shell), AVALONIA_TELEMETRY_OPTOUT='1')
    env['LEAF_PYTHON_MARKER'] = str(marker)
    env['DSP_ALGO_WORKER'] = json.dumps([str(fake)])
    env.pop('DSP_UI_LANGUAGE', None)
    env.pop('DSP_SHELL_SPLASH', None)
    if index > SPLASH_RUNS:
        env['DSP_SHELL_SPLASH'] = '0'
    proc = subprocess.run([str(exe), '--smoke', str(seconds), str(result), '--scenario', 'shell-tour'],
                          env=env, capture_output=True, timeout=seconds + 120)
    if not result.is_file():
        return {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    r = json.loads(result.read_text(encoding='utf-8'))
    r['exit'] = proc.returncode
    r['python_marker_empty'] = not marker.exists() or marker.stat().st_size == 0
    return r


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', required=True)
    ap.add_argument('--tests', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--runs', type=int, default=5)
    ap.add_argument('--notes', type=int, default=216)
    ap.add_argument('--seconds', type=float, default=60)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix='dsp_shell_smoke_'))
    runs = []
    try:
        for i in range(1, a.runs + 1):
            r = one_run(Path(a.exe), Path(a.tests), work, i, a.notes, a.seconds)
            r['run'] = i
            r['pass'] = bool(r.get('ok')) and r.get('exit') == 0 and r.get('max_ui_gap_s', 99) < GAP_LIMIT \
                and r.get('notes_entries') == a.notes and r.get('algo_state') == 'BuiltIn' and r.get('python_launches') == 0 and r.get('python_marker_empty') is True and len(r.get('visited', [])) == 14 \
                and r.get('pdf_tools_menu_items') == 8 \
                and r.get('splash_shown') == (i <= SPLASH_RUNS) and (r.get('splash_ms') is not None) == (i <= SPLASH_RUNS)
            runs.append(r)
            print('run %d: %s gap %.3f s, notes %s, Python launches %s, splash %s ms, %s' % (
                i, 'PASS' if r['pass'] else 'FAIL', r.get('max_ui_gap_s', -1), r.get('notes_entries'),
                r.get('python_launches'), r.get('splash_ms'), r.get('error') or 'ok'), flush=True)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    gaps = [r.get('max_ui_gap_s', 99) for r in runs]
    firsts = [r.get('first_tick_s', -1) for r in runs]
    summary = {
        'schema': 'dsp.shell-smoke/1', 'runs': runs, 'notes': a.notes, 'gap_limit_s': GAP_LIMIT,
        'max_ui_gap_median_s': round(statistics.median(gaps), 3) if gaps else None,
        'max_ui_gap_max_s': max(gaps) if gaps else None,
        'first_tick_median_s': round(statistics.median(firsts), 3) if firsts else None,
        'splash_ms': [r.get('splash_ms') for r in runs],
        'pass': len(runs) == a.runs and all(r['pass'] for r in runs),
        'judgement': 'AUTOMATED_PASS_ONLY (window driven automatically)',
    }
    (ev / 'shell_smoke.json').write_text(json.dumps(summary, ensure_ascii=False, indent=1), encoding='utf-8')
    print('SHELL SMOKE: %s, %d/%d runs pass, longest UI gap median %s s (max %s s), first frame median %s s, splash ms %s' % (
        'PASS' if summary['pass'] else 'FAIL', sum(r['pass'] for r in runs), a.runs, summary['max_ui_gap_median_s'],
        summary['max_ui_gap_max_s'], summary['first_tick_median_s'], summary['splash_ms']))
    return 0 if summary['pass'] else 1


if __name__ == '__main__':
    sys.exit(main())
