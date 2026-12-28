# -*- coding: utf-8 -*-
"""S4.7 acceptance checks for the distribution and retirement inventory."""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path, PurePosixPath

from make_dist import (FORBIDDEN_NAMES, FORBIDDEN_SUFFIXES, INVENTORY, MANIFEST, ROOT, distribution_files,
                       file_record, make_dist)
from run_suite import throwaway_env


def require(condition, message):
    if not condition:
        raise ValueError(message)


def test_t196(work):
    workspace = Path(tempfile.mkdtemp(prefix='leaf-portable-', dir=work))
    # Package the current code into this test's own folder, so the check never depends on an older dist\Leaf.
    original = workspace / 'built' / 'Leaf'
    original.parent.mkdir()
    make_dist(str(original))
    distribution_files(original)
    folder = workspace / 'Leaf relocated'
    shutil.copytree(original, folder)
    expected = json.loads((folder / MANIFEST).read_text(encoding='utf-8'))['files']
    actual = [file_record(p, folder) for p in distribution_files(folder) if p != folder / MANIFEST]
    require(expected == actual, 'The relocated files differ from MANIFEST.json.')
    files = {entry['path'] for entry in actual}
    require(not any(PurePosixPath(p).suffix.lower() in {'.py', '.pyc'} for p in files)
            and not any(PurePosixPath(p).name.lower() == 'requirements.txt' for p in files),
            'Python source, bytecode, or requirements in the distribution.')
    require('engine/bin/DspEngine.Worker.exe' in files, 'Engine worker is missing.')
    require(not any(Path(p).name.lower() == 'duplexscanpdf.notes.exe' for p in files),
            'Independent notes launcher is in the distribution.')
    # Checked again here, independently of make_dist's own refusal (spec section 7, T196 item 4).
    # S6.65 (H1 A, the user 2026-12-20): models/runtime/<file> (llama.cpp) is the one exception to 'models'; every name in it is still checked.
    runtime = {p for p in files if PurePosixPath(p).parts[:2] == ('models', 'runtime') and len(PurePosixPath(p).parts) == 3}
    require('models/runtime/llama-server.exe' in runtime and 'models/runtime/RUNTIME.json' in runtime, 'The chat runtime is missing.')
    listed = json.loads((folder / 'models/runtime/RUNTIME.json').read_text(encoding='utf-8'))['files']
    require({PurePosixPath(p).name for p in runtime} == {'RUNTIME.json', *listed}, 'The chat runtime has other files than RUNTIME.json lists.')
    require(not any(p.lower().endswith('.gguf') for p in files), 'A model is in the distribution.')
    for relative in files:
        for part in PurePosixPath(relative).parts[1 if relative in runtime else 0:]:
            require(not any(s.lower() in FORBIDDEN_SUFFIXES for s in PurePosixPath(part).suffixes)
                    and not any(term in part.lower() for term in FORBIDDEN_NAMES),
                    f'Forbidden file in the distribution: {relative}')
    require(not any(PurePosixPath(p).name.lower() == 'google_oauth_client.json' for p in files),
            'OAuth client file is in the distribution.')

    env = throwaway_env(workspace / 'profile')
    shell, notes = workspace / 'shell', workspace / 'notes'
    for directory in (shell, notes, workspace / 'temp', workspace / 'library'):
        directory.mkdir()
    (shell / 'settings.json').write_text('{"Version":1,"UiLanguage":"en-US","Splash":false}', encoding='utf-8')
    (shell / 'community_preferences.json').write_text(
        '{"accepted_notice_version":"draft-0.7.6-1","accepted_notice_utc":"2026-11-20T00:00:00+00:00"}', encoding='utf-8')
    (notes / 'roots.json').write_text(json.dumps({'Version': 1, 'Roots': [str(workspace / 'library')]}),
                                     encoding='utf-8')
    for name in ('DSP_ALGO_WORKER', 'DSP_ENGINE_WORKER', 'DSP_ENGINE_LOCK', 'DSP_UI_LANGUAGE'):
        env.pop(name, None)
    env.update(DSP_NOTES_DATA=str(notes), DSP_SHELL_DATA=str(shell), DSP_SHELL_SPLASH='0',
               DSPDF_MODELS=str(workspace / 'no-models'), TEMP=str(workspace / 'temp'),
               TMP=str(workspace / 'temp'), PYTHONDONTWRITEBYTECODE='1')
    marker = workspace / 'python-launches.log'
    fake = workspace / 'fake-python.cmd'
    fake.write_bytes(b'@echo off\r\necho called>>"%LEAF_PYTHON_MARKER%"\r\nexit /b 1\r\n')
    env.update(DSP_ALGO_WORKER=json.dumps([str(fake)]), LEAF_PYTHON_MARKER=str(marker))
    result = workspace / 'smoke.json'
    proc = subprocess.run(['cmd.exe', '/d', '/c', r'.\Leaf Studio.bat', '--smoke', '25', str(result), '--scenario', 'shell-tour'],
                          env=env, cwd=folder, capture_output=True, timeout=85)
    (workspace / 'launch.log').write_bytes(proc.stdout + proc.stderr)
    require(proc.returncode == 0 and result.is_file(), f'Launch or smoke report failed: {workspace}')
    smoke = json.loads(result.read_text(encoding='utf-8'))
    require(smoke['ok'] and len(smoke['visited']) == 14, f'Shell tour failed: {smoke}')   # S6.9 (W1 A, user 2026-11-30): + projects; S6.21 (E1 A): + explorer; S6.61 (user 2026-12-20): + workbench
    require(smoke['engine_status'] == 'Found', f"Engine: {smoke['engine_status']}")
    require(smoke['algo_state'] == 'BuiltIn' and smoke['python_launches'] == 0 and not marker.exists(),
            'Leaf launched Python or did not report built-in algorithms.')
    require(smoke['max_ui_gap_s'] < 1.5, f"GUI pause exceeded the limit: {smoke['max_ui_gap_s']}")
    require(not (folder / 'algo' / 'algo_worker.py').exists(), 'Packaged Python service is present.')
    return f'{len(actual) + 1} files, engine found, built-in algorithms, no packaged Python service, {workspace}'


def test_t198():
    inventory = json.loads(INVENTORY.read_text(encoding='utf-8'))['files']
    by_path = {entry['path']: entry for entry in inventory}
    tk_launchers = re.compile(r'(build_DuplexScanPDFV0\.10\.1\.bat|legacy/(?:run|build)_DuplexScanPDF[^/]*\.bat|[^/]+\.spec)')
    tk_regression = {
        'tests/test_first_launch_v076.py', 'tests/test_notes_center_nc1c.py',
        'tests/test_notes_center_v0101.py', 'tests/test_translate_bg_s4c.py',
        'legacy/run_tests_V7.9.10.bat', 'tools/english_ui_sweep.py',
        'tools/startup_smoke.py', 'tools/measure_startup.py',
    }
    expected = {}
    for path, entry in by_path.items():
        if entry['classification'] != 'tk_only':
            continue
        if tk_launchers.fullmatch(path):
            expected[path] = 'D272'
        elif re.fullmatch(r'tests/gui_[^/]+\.py', path) or path in tk_regression:
            expected[path] = 'D273'
    expected['run_DuplexScanPDFV0.10.1.bat'] = 'D272'
    expected['run_notes_app.bat'] = 'D278'
    # The dispatch leaves tests imported by retained tests or reference scripts in place.
    for path in tuple(expected):
        if not path.startswith('tests/'):
            continue
        if any(ref['kind'] in {'import', '__import__', 'importlib.import_module'} and ref['source'] not in expected
               for ref in by_path[path]['imported_by']):
            expected.pop(path)

    # S6.83i (I1 A, the user 2026-12-25): the old repository (C:\\DSPDF) no longer exists, so its _to_delete\\S4.7 archive
    # cannot be read.  What stays checkable here: every file S4.7 retired is absent from Leaf, and every retirement
    # list in Leaf's own _to_delete has well-formed rows naming files that are not in the repository.
    present = sorted(relative for relative in expected if (ROOT / relative).exists())
    require(not present, f'Retired files are back in Leaf: {present}')
    row = re.compile(r'^\| `([^\x60]+)` \| ([^|]+) \| (\d+) \| `([0-9a-fA-F]{64})` \|$')
    lists = sorted((ROOT / '_to_delete').glob('*/LIST.md'))
    rows = 0
    for list_path in lists:
        for line in list_path.read_text(encoding='utf-8').splitlines():
            if not line.startswith('| `'):
                continue
            match = row.fullmatch(line)
            require(match is not None, f'Invalid retirement row in {list_path}: {line}')
            require(not (ROOT / match.group(1)).exists(), f'Listed as retired but still in Leaf: {match.group(1)}')
            rows += 1
    return f'{len(expected)} retired files absent from Leaf; {len(lists)} retirement lists in _to_delete ({rows} rows) well formed'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--only', choices=('T196', 'T198'), required=True)
    parser.add_argument('--work', type=Path)
    args = parser.parse_args()
    if args.only == 'T196' and (args.work is None or not args.work.is_dir()):
        parser.error('T196 requires an existing --work directory')
    try:
        detail = test_t196(args.work.resolve()) if args.only == 'T196' else test_t198()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as exc:
        print(f'FAIL {args.only}: {exc}')
        return 1
    verdict = 'AUTOMATED_PASS_ONLY' if args.only == 'T196' else 'PASS'
    print(f'{verdict} {args.only}: {detail}')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
