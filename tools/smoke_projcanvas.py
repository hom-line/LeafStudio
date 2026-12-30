# -*- coding: utf-8 -*-
"""VW2a (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md 5): the real Leaf Studio.exe window, scenario project-canvas, 5 runs
(CLAUDE.md rule 6 / section 3: same script, same PC, 5 runs). Each run gets its own throw-away data folder (DSP_SHELL_DATA,
so the projects, settings, notes and caches of the person are never read or written) and the runs share one folder of
2,000 made-up files (text files and small PNG pictures) that the program only reads.

    python tools/smoke_projcanvas.py --exe "<Leaf Studio.exe>" --evidence <dir> [--runs 5] [--seconds 120]

The program makes a workspace and a project with that folder, turns 專案畫布 on, opens the 畫布 tab and then: 全部顯示, zooms in,
pans, zooms out, 縮略圖, 全部顯示, zooms in (pictures are asked for), 導圖, searches a name and goes to it, closes the search.
Pass: every run ok, 2,000 files on the canvas, something found, pictures asked for, the longest UI-thread gap < 1.5 s.
Prints one line starting with "PROJECT CANVAS SMOKE". Exit 0 pass, 1 fail. Driven automatically: AUTOMATED_PASS_ONLY at most.
"""
import argparse
import json
import os
import shutil
import statistics
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

GAP_LIMIT = 1.5
FOLDERS, PER_FOLDER, PICTURES = 20, 100, 5


def png(width, height, rgb):
    """A small one-colour PNG, made here (no picture library)."""
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)
    row = b'\x00' + bytes(rgb) * width
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(row * height)) + chunk(b'IEND', b''))


def make_files(folder):
    for f in range(FOLDERS):
        d = folder / ('folder%02d' % f)
        d.mkdir(parents=True)
        for i in range(PER_FOLDER):
            n = f * PER_FOLDER + i
            if i < PICTURES:
                (d / ('picture%04d.png' % n)).write_bytes(png(64, 48, ((n * 37) % 256, (n * 91) % 256, 160)))
            else:
                (d / ('file%04d.txt' % n)).write_text('檔案 %d\n第二行\n第三行\n' % n, encoding='utf-8')


REAL = ('Leaf Studio', 'DuplexScanPDF', 'Leaf', 'test_notes')


def real_folders():
    """The person's own folders (CLAUDE.md 1.3): every file's size and time, to see afterwards that nothing changed."""
    seen = {}
    for base in (os.environ.get('APPDATA', ''), os.environ.get('LOCALAPPDATA', '')):
        for name in REAL:
            top = Path(base) / name if base else None
            if top is None or not top.is_dir():
                continue
            for p in top.rglob('*'):
                try:
                    st = p.stat()
                except OSError:
                    continue
                if p.is_file():
                    seen[str(p)] = (st.st_size, st.st_mtime_ns)
    return seen


def one_run(exe, work, folder, index, seconds):
    run_dir = work / ('run%d' % index)
    shell = run_dir / 'shell'
    shell.mkdir(parents=True)
    # the first-launch notice is accepted beforehand (the notice is T111's subject, not this one's)
    (shell / 'community_preferences.json').write_text(json.dumps(
        {'accepted_notice_version': 'draft-0.7.6-1', 'accepted_notice_utc': '2026-11-20T00:00:00+00:00'}), encoding='utf-8')
    for d in ('notesdata', 'roaming', 'local'):
        (run_dir / d).mkdir()
    result = run_dir / 'smoke.json'
    # like tools/make_manual_kit.py: APPDATA and LOCALAPPDATA of the run's own too, never the person's
    env = dict(os.environ, DSP_SHELL_DATA=str(shell), DSP_NOTES_DATA=str(run_dir / 'notesdata'), AVALONIA_TELEMETRY_OPTOUT='1',
               DSP_SHELL_SPLASH='0', APPDATA=str(run_dir / 'roaming'), LOCALAPPDATA=str(run_dir / 'local'))
    env.pop('DSP_UI_LANGUAGE', None)
    proc = subprocess.run([str(exe), '--smoke', str(seconds), str(result), '--scenario', 'project-canvas', '--folder', str(folder)],
                          env=env, capture_output=True, timeout=seconds + 120)
    if not result.is_file():
        return {'ok': False, 'error': 'no result (exit %s) %s' % (proc.returncode, proc.stderr.decode('utf-8', 'replace')[:300])}
    r = json.loads(result.read_text(encoding='utf-8'))
    r['exit'] = proc.returncode
    return r


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--runs', type=int, default=5)
    ap.add_argument('--seconds', type=float, default=120)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix='dsp_projcanvas_smoke_'))
    files = FOLDERS * PER_FOLDER
    runs = []
    before = real_folders()
    try:
        folder = work / 'files'
        make_files(folder)
        for i in range(1, a.runs + 1):
            r = one_run(Path(a.exe), work, folder, i, a.seconds)
            r['run'] = i
            r['pass'] = bool(r.get('ok')) and r.get('exit') == 0 and r.get('max_ui_gap_s', 99) < GAP_LIMIT \
                and r.get('cards', 0) >= files and r.get('grid_cards', 0) >= files and r.get('hits', 0) >= 1 \
                and r.get('pictures_asked', 0) >= 1
            runs.append(r)
            print('run %d: %s gap %.3f s after %s, cards %s, found %s, pictures %s, %s' % (
                i, 'PASS' if r['pass'] else 'FAIL', r.get('max_ui_gap_s', -1), r.get('max_ui_gap_after'), r.get('cards'),
                r.get('hits'), r.get('pictures_asked'), r.get('error') or 'ok'), flush=True)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    after = real_folders()
    changed = sorted(k for k in set(before) | set(after) if before.get(k) != after.get(k))
    gaps = [r.get('max_ui_gap_s', 99) for r in runs]
    summary = {
        'schema': 'dsp.projcanvas-smoke/1', 'runs': runs, 'files': files, 'gap_limit_s': GAP_LIMIT,
        'max_ui_gap_median_s': round(statistics.median(gaps), 3) if gaps else None,
        'max_ui_gap_max_s': max(gaps) if gaps else None,
        'real_folders_files': len(before), 'real_folders_changed': changed[:50],
        'pass': len(runs) == a.runs and all(r['pass'] for r in runs) and not changed,
        'judgement': 'AUTOMATED_PASS_ONLY (window driven automatically)',
    }
    (ev / 'projcanvas_smoke.json').write_text(json.dumps(summary, ensure_ascii=False, indent=1), encoding='utf-8')
    print('PROJECT CANVAS SMOKE: %s, %d/%d runs pass, longest UI gap median %s s (max %s s), the person\'s folders: %s' % (
        'PASS' if summary['pass'] else 'FAIL', sum(r['pass'] for r in runs), a.runs, summary['max_ui_gap_median_s'],
        summary['max_ui_gap_max_s'], '%d changed' % len(changed) if changed else 'unchanged (%d files)' % len(before)))
    return 0 if summary['pass'] else 1


if __name__ == '__main__':
    sys.exit(main())
