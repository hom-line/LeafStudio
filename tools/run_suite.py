# -*- coding: utf-8 -*-
"""S1: one entry for the whole DuplexScanPDF suite (run by run_suite_tests.bat).

    python tools/run_suite.py [--only dsp|notes|notescore|shell|studio|engine|e2e] [--quick] [--no-wait] [--keep]
    python tools/run_suite.py --category LeafStudio-筆記   (S6.83i: one category of Shell tests; tests/categories.json)

Sections (D13: the three products become one DuplexScanPDF; this is the safety net):

  dsp     Python 服務模組（dsp）: compile the repository's .py files, unit tests in tests/.  S5.3b (U9 A): the
          only Python left is the test tooling (tools/, tests/); Leaf's own code is all C#.
          S5.2e (Q11 A): there is no legacy section any more; every old-repository test was matched to a
          Leaf test or retired by the user (tools/s52_legacy_dropped.json, a record only).  The Tk answers
          are frozen in tests/reference; no run makes a Tk copy (tools/freeze_tk_reference.py does, by hand).
  notes   test_notes (R5-K): COPY the source to a throw-away folder, build and run the
          console test projects, build the WPF Release, check bridge.capabilities.json,
          28/28 historical regression (--quick: skipped).
  notescore  NC N1c: the new notes centre in this repo (notes folder): Notes.Core.Tests, Notes.UI.Tests
          (headless Avalonia, packages from the local cache, --locked-mode) and the real-window
          smoke (5 runs, longest UI-thread gap < 1.5 s).  No .NET SDK -> NOT_RUN.  --quick: no smoke.
  shell   S4.0: the one-window Leaf Studio.exe (S6.20; was DuplexScanPDF.exe) (app folder): S5.3 retired-Python check, Shell.Tests (headless),
          Imaging.Tests (S4.8a restore: I1-I11, E1 real engine, P1), Collection.Tests,
          Leaf.Contracts.Tests (S6.1: the shared contracts, K1-K9), Leaf.Registry.Tests (S6.2: the project registry, R1-R12; S6.10: R13),
          Leaf.Artifacts.Tests (S6.3: sources, artifacts, blobs and the repair after a real kill, A1-A13),
          Leaf.Tasks.Tests (S6.4: tasks, leases, the claim race and a killed worker, J1-J12),
          Leaf.Blocks.Tests (S6.5: block notes, versions, proposals, lifecycles, copy and SVG safety, BC1-BC12; S6.15: links between notes, BC13-BC18),
          Leaf.Search.Tests (S6.6: knowledge search, Chinese exact queries, permissions, stale, cache keys, SR1-SR13),
          Leaf.Tools.Tests (S6.7: the tool bus, permissions, approvals, records, adapters, TL1-TL14),
          Leaf.Agents.Tests (S6.8: plans, roles, QA, handoffs and the MVP-C run, AG1-AG14),
          Leaf.Workspace.Tests (S6.9: the 專案 page's service, WS1-WS12; S6.10: its files, WS13-WS24;
          S6.11: the note editor, WS25-WS34; S6.12: workflows and handoffs, WS35-WS44; ... S6.19: audio, WS87-WS94),
          Leaf.Worker.Tests (S6.13: the local worker, LW1-LW12), Leaf.Bridge.Tests (S6.34: the bridge to Leaf Chat,
          BR1-BR31), Leaf.Tools.Engine.Tests (S6.13: the engine tool with
          the real engine, EN1-EN8; no engine -> NOT_RUN),
          real-window smoke shell-tour (5 runs, gap < 1.5 s), project canvas (VW2a, 5 runs).  No .NET SDK -> NOT_RUN.  --quick: no smoke.
  studio  PDF Studio (WP4-D): COPY the source, relax global.json in the copy only (it pins
          SDK 10.0.402 with roll-forward disabled; user decision 2026-11-03), build the tests
          and the Worker, run the modes in suite_components.json.  --security-wp4b checks the
          formal candidate Worker read-only.
  engine  DspEngine (S3, D18 private repo): COPY the source, offline build from its
          packages-approved feed, run DspEngine.Tests, publish the self-contained Worker,
          verify worker.manifest.json and re-run the tests against the published Worker (S5.3b, U13 A: the
          parity items against the retired Python are gone).
  e2e     Round trips with the real programs: flow A (DuplexScanPDF -> test_notes import_pdf),
          flow B (test_notes' own protocol library writes present_pdf -> DuplexScanPDF
          --present) and the capability file (S5.3b, U12 A: the PDF Studio item retired with pdfstudio_bridge).

Rules: the component folders are never written (before/after file listing must match);
every run uses its own APPDATA / LOCALAPPDATA; a missing component is NOT_RUN with the
reason, never a silent pass.  Automated GUI round trips are AUTOMATED_PASS_ONLY.
Writes test_reports/run_suite_<time>.txt / .json and evidence/S1/<time>/.
"""
from __future__ import annotations
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CONFIG = ROOT / 'suite_components.json'
sys.path.insert(0, str(ROOT / 'tools'))
import tk_reference                                     # noqa: E402  S5.1t: the frozen Tk answers
SECTIONS = ('dsp', 'notes', 'notescore', 'shell', 'studio', 'engine', 'e2e')
# S6.83i (I5 A, the user 2026-12-25): what the report calls each section (the short names stay in the JSON and --only)
SECTION_TITLES = {'dsp': 'LeafStudio-服務模組（dsp）', 'notes': 'LeafStudio-舊筆記程式（notes）',
                  'notescore': 'LeafStudio-筆記中心（notescore）', 'shell': 'LeafStudio-主程式（shell）',
                  'studio': 'LeafStudio-PDF Studio（studio）', 'engine': 'LeafStudio-PDF 引擎（engine）',
                  'e2e': 'LeafStudio-端對端（e2e）', 'integrity': 'LeafStudio-原檔保護（integrity）'}
CATEGORIES_FILE = ROOT / 'tests' / 'categories.json'   # S5.2e (Q11 A): no legacy section
DEFAULT_SECTIONS = ('dsp', 'notescore', 'shell', 'e2e')   # S5.0 (M6 A): notes, studio, engine only with --only
COLLECTION_REFERENCES = (('s41', '--reference'), ('s42', '--reference42'), ('s43', '--reference43'), ('s43b', '--reference43b'),
                         ('s43c', '--reference43c'), ('s43c2', '--reference43c2'))
COPY_SKIP = {'bin', 'obj', '.git', '.vs', 'evidence', 'TestResults', '.packages', '.tools', '__pycache__'}
ENGINE_COPY_SKIP = COPY_SKIP | {'artifacts'}       # engine build output from the developer's own publish runs
NO_WINDOW = 0x08000000 if os.name == 'nt' else 0


# --------------------------------------------------------------------- helpers
def titled(env, category):
    """S6.83i (I4 A, the user 2026-12-25): the real windows a test opens say so in their title (LeafStudio-測試-<類別> · …)."""
    return dict(env, LEAF_TEST_TITLE='LeafStudio-測試-' + category)


class Out:
    def __init__(self, path):
        self.fp = open(path, 'w', encoding='utf-8')

    def line(self, text=''):
        print(text, flush=True)
        self.fp.write(text + '\n')
        self.fp.flush()


def load_config(path=CONFIG):
    cfg = json.loads(Path(path).read_text(encoding='utf-8'))
    notes, studio = cfg.setdefault('test_notes', {}), cfg.setdefault('pdfstudio', {})
    engine = cfg.setdefault('engine', {})
    engine['source'] = os.environ.get('DSP_SUITE_ENGINE_SOURCE') or engine.get('source', '')
    notes['root'] = os.environ.get('DSP_SUITE_NOTES_ROOT') or notes.get('root', '')
    studio['source'] = os.environ.get('DSP_SUITE_STUDIO_SOURCE') or studio.get('source', '')
    studio['candidate_worker'] = os.environ.get('DSP_SUITE_STUDIO_WORKER') or studio.get('candidate_worker', '')
    tk = cfg.setdefault('tk_reference', {})
    tk['source'] = os.environ.get('LEAF_SUITE_TK_SOURCE') or tk.get('source', '')
    fixtures = cfg.setdefault('engine_fixtures', {})
    fixtures['path'] = os.environ.get('DSP_ENGINE_FIXTURES') or fixtures.get('path', '')
    return cfg


TK_COPY_SKIP = COPY_SKIP | {'dist', 'build', 'test_reports', '_to_delete'}


def make_tk_copy(cfg, work):
    """S5.0 (M1 A, L2' A): a throw-away copy of the old repository (read only, never run in place).  S5.2e: only
    tools/freeze_tk_reference.py uses it (re-freezing the Tk answers by hand); no suite run does.  Its engine/bin
    is Leaf's (same engine.lock.json).  -> the copy's folder, or None when the source is missing."""
    src = Path(cfg['tk_reference'].get('source') or '')
    if not (src / 'tools' / 's41_reference.py').is_file():
        return None
    dst = work / 'tk'
    shutil.copytree(src, dst, ignore=lambda d, names: [n for n in names if n in TK_COPY_SKIP])
    shutil.copytree(ROOT / 'engine' / 'bin', dst / 'engine' / 'bin', dirs_exist_ok=True)
    # tests/test_text_control_chars.py lists the tracked files with git ls-files.  The source is clean (no untracked,
    # unignored files), so a fresh index of the copy holds the same files; the source's .git is never touched.
    subprocess.run(['git', 'init', '-q'], cwd=dst, check=True, capture_output=True)
    subprocess.run(['git', '-c', 'core.autocrlf=false', 'add', '-A'], cwd=dst, check=True, capture_output=True)
    return dst


def listing(root):
    """{relative path: (size, mtime_ns)} of every file outside .git - any write shows up."""
    out = {}
    root = Path(root)
    if not root.is_dir():
        return out
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d != '.git']
        for name in filenames:
            p = Path(dirpath) / name
            try:
                st = p.stat()
            except OSError:
                continue
            out[str(p.relative_to(root))] = (st.st_size, st.st_mtime_ns)
    return out


def copy_source(src, dst):
    shutil.copytree(src, dst, ignore=lambda d, names: [n for n in names if n in COPY_SKIP])
    return Path(dst)


def run(cmd, log, *, cwd=None, env=None, timeout=1800):
    """-> (exit code, output text); everything goes to ``log``."""
    t0 = time.monotonic()
    with open(log, 'a', encoding='utf-8') as fp:
        fp.write('\n$ %s\n' % ' '.join(str(c) for c in cmd))
        try:
            proc = subprocess.run([str(c) for c in cmd], cwd=cwd, env=env, capture_output=True, timeout=timeout,
                                  creationflags=NO_WINDOW)
            text = (proc.stdout + proc.stderr).decode('utf-8', 'replace')
            code = proc.returncode
        except subprocess.TimeoutExpired as exc:
            text = ((exc.stdout or b'') + (exc.stderr or b'')).decode('utf-8', 'replace') + '\nTIMEOUT'
            code = -1
        except OSError as exc:
            text, code = '%s: %s' % (type(exc).__name__, exc), -2
        fp.write(text)
        fp.write('\n[exit %s, %.1f s]\n' % (code, time.monotonic() - t0))
    return code, text


def throwaway_env(base):
    """Own APPDATA / LOCALAPPDATA (user packages stay visible), first-launch notice accepted."""
    real = os.environ.get('APPDATA', '')
    # .NET ignores APPDATA / LOCALAPPDATA (it asks Windows for the known folders), so test_notes
    # gets its own test-only override: <base>\roaming and <base>\local, the same folders as ours
    env = dict(os.environ, PYTHONIOENCODING='utf-8', PYTHONUTF8='1', APPDATA=str(base / 'roaming'),
               LOCALAPPDATA=str(base / 'local'), DS_REAL_APPDATA=str(base / 'not-real'),
               TESTNOTES_TEST_PROFILE=str(base), DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1',
               AVALONIA_TELEMETRY_OPTOUT='1',
               # S6.82b: a build's 15 or so MSBuild processes stayed for minutes with up to 3 GB: Imaging I25 and I28 then
               # stopped with BG_MEMORY_LOW.  Now they end with the build
               MSBUILDDISABLENODEREUSE='1')
    env.setdefault('PYTHONUSERBASE', os.path.join(real, 'Python') if real else '')
    for k in ('roaming', 'local'):
        (base / k).mkdir(parents=True, exist_ok=True)
    # S4.1 (D67): the shell starts the algorithm service's Python with -E, which ignores PYTHONUSERBASE, so that
    # Python looks for user packages (Pillow) under the throwaway APPDATA.  A .pth file there names the real
    # user site-packages folder (a line of text; no link, nothing of the user's is copied or moved).
    try:
        import site
        real_site = Path(site.getusersitepackages())
        if real and real_site.is_dir() and Path(real) in real_site.parents:
            fake_site = base / 'roaming' / real_site.relative_to(real)
            fake_site.mkdir(parents=True, exist_ok=True)
            (fake_site / 'real_user_site.pth').write_text(str(real_site) + '\n', encoding='utf-8')
    except (OSError, ValueError):
        pass
    done = subprocess.run([sys.executable, str(ROOT / 'tools' / 'prepare_test_settings.py'), env['APPDATA']], env=env,
                          capture_output=True, cwd=str(ROOT))
    if done.returncode != 0:                           # S5.2b (Q7 A): this used to fail silently since S5.0
        raise RuntimeError('prepare_test_settings failed: ' + (done.stdout + done.stderr).decode('utf-8', 'replace').strip())
    return env


# fix-tests G1 (user 2026-12-27): one run_suite at a time on this computer.  Two suites at once (each session used --no-wait)
# made the speed tests (T14, T46, T68, T71, T77, T106) fail for the other one.  The lock is a byte of a file in the user's own
# Temp folder (not %TEMP%, which each session may set to its own folder); Windows lets it go when the process ends, also on a
# crash.  What the holder started (the suite's own Python tests call main()) is told by SUITE_LOCK_HELD and does not wait.
SUITE_LOCK_HELD = 'LEAF_SUITE_LOCK_HELD'
_suite_lock = None


def suite_lock_path():
    if os.environ.get('LEAF_SUITE_LOCK'):                 # the tests' own file
        return Path(os.environ['LEAF_SUITE_LOCK'])
    home = os.environ.get('USERPROFILE') or str(Path.home())
    return Path(home) / 'AppData' / 'Local' / 'Temp' / 'LeafStudio-run_suite.lock'


def take_suite_lock(say=print, poll=15.0, give_up=None, path=None):
    """Waits until no other run_suite holds the lock, then holds it (until release_suite_lock or the end of the process).
    Returns what to write in the report; None when give_up seconds passed without it."""
    global _suite_lock
    if os.environ.get(SUITE_LOCK_HELD):
        return 'held by the run that started this one'
    if os.name != 'nt':
        return 'n/a'
    import msvcrt
    path = path or suite_lock_path()
    path.parent.mkdir(parents=True, exist_ok=True)
    info = path.with_name(path.name + '.info')
    fh = open(path, 'a+b')
    t0 = time.monotonic()
    said = 0.0
    while True:
        try:
            fh.seek(0)
            msvcrt.locking(fh.fileno(), msvcrt.LK_NBLCK, 1)
            break
        except OSError:
            waited = time.monotonic() - t0
            if give_up is not None and waited >= give_up:
                fh.close()
                return None
            if said == 0.0 or waited - said >= 300:
                try:
                    holder = info.read_text(encoding='utf-8').strip()
                except OSError:
                    holder = 'unknown'
                say('waiting for another run_suite to end (%s), %.0f s so far' % (holder, waited))
                said = waited or 0.001
            time.sleep(poll)
    _suite_lock = fh
    os.environ[SUITE_LOCK_HELD] = '1'
    try:
        info.write_text('pid %d, %s, since %s' % (os.getpid(), ROOT, time.strftime('%H:%M:%S')), encoding='utf-8')
    except OSError:
        pass
    waited = time.monotonic() - t0
    return 'waited %.0f s for another run_suite' % waited if waited >= 1 else 'no other run_suite'


def release_suite_lock():
    global _suite_lock
    if _suite_lock is None:
        return
    import msvcrt
    try:
        _suite_lock.seek(0)
        msvcrt.locking(_suite_lock.fileno(), msvcrt.LK_UNLCK, 1)
    except OSError:
        pass
    _suite_lock.close()
    _suite_lock = None
    os.environ.pop(SUITE_LOCK_HELD, None)


def wait_idle_cpu(limit=10, seconds=300):
    if os.name != 'nt':
        return 'n/a'
    ps = ('$t=Get-Date; do { $l=(Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average;'
          ' if ($l -lt %d) { break }; Start-Sleep -Seconds 15 } while (((Get-Date)-$t).TotalSeconds -lt %d);'
          " 'cpu ' + $l + '%% after ' + [int]((Get-Date)-$t).TotalSeconds + ' s'" % (limit, seconds))
    try:
        return subprocess.run(['powershell', '-NoProfile', '-Command', ps], capture_output=True, text=True,
                              timeout=seconds + 60).stdout.strip()
    except (OSError, subprocess.TimeoutExpired) as exc:
        return 'cpu check failed: %s' % exc


class Section:
    def __init__(self, name):
        self.name, self.verdict, self.items, self.notes, self.seconds = name, 'NOT_RUN', [], [], 0.0

    def item(self, label, ok, detail=''):
        """ok: True / False / None (= NOT_RUN)."""
        self.items.append({'item': label, 'result': {True: 'PASS', False: 'FAIL', None: 'NOT_RUN'}[ok],
                           'detail': str(detail)[:400]})

    def close(self):
        results = [i['result'] for i in self.items]
        self.verdict = 'FAIL' if 'FAIL' in results else ('PASS' if 'PASS' in results else 'NOT_RUN')
        return self


# --------------------------------------------------------------------- 1. DuplexScanPDF
def section_dsp(ctx):
    """S5.0: Leaf's own Python service modules (S5.2e: the old repository's suite is no longer run)."""
    s = Section('dsp')
    env = throwaway_env(ctx['work'] / 'dsp_appdata')
    log = ctx['ev'] / 'dsp.log'
    code, text = run([sys.executable, '-B', str(ROOT / 'tools' / 'compile_project.py')], log, cwd=ROOT, env=env, timeout=600)
    s.item('compile', code == 0, next((l for l in reversed(text.splitlines()) if l.strip()), 'exit %s' % code))
    code, text = run([sys.executable, '-m', 'unittest', 'discover', '-s', 'tests', '-p', 'test_*.py'], log,
                     cwd=ROOT, env=dict(env, DSP_UI_LANGUAGE='zh-TW'), timeout=1800)
    ran = next((l for l in reversed(text.splitlines()) if l.startswith('Ran ')), '')
    s.item('unit', code == 0, ran + ' ' + next((l for l in reversed(text.splitlines()) if l.startswith(('OK', 'FAILED'))), ''))
    return s.close()


def shell_tests_dll(ctx, env, log):
    """S5.1t: Shell.Tests built once per run (restore --locked-mode, Release) -> the dll, or None."""
    if 'shell_tests' not in ctx:
        dotnet = shutil.which('dotnet')
        proj = ROOT / 'app' / 'Shell.Tests' / 'Shell.Tests.csproj'
        ok = bool(dotnet)
        for cmd in (['restore', str(proj), '--locked-mode'], ['build', str(proj), '-c', 'Release', '-nologo', '-v', 'q', '--no-restore']):
            if ok:
                code, _ = run([dotnet] + cmd, log, cwd=ROOT, env=env, timeout=900)
                ok = code == 0
        dll = ROOT / 'app' / 'Shell.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.dll'
        ctx['shell_tests'] = dll if ok and dll.is_file() else None
    return ctx['shell_tests']


# --------------------------------------------------------------------- 1b. new notes centre (NC)
def _dotnet_summary(text, prefix):
    return next((l for l in reversed(text.splitlines()) if l.startswith(prefix)), '')


def section_notescore(ctx):
    """NC N1c: build in place like run_notes_core_tests.bat / run_notes_ui_tests.bat (the repo's
    own notes folder; bin / obj are git-ignored) and run the tests with evidence under the S1 run."""
    s = Section('notescore')
    env = throwaway_env(ctx['work'] / 'notescore_appdata')
    log = ctx['ev'] / 'notescore.log'
    dotnet = shutil.which('dotnet')
    if not dotnet:
        for label in ('Notes.Core tests', 'Notes.UI tests', 'desktop smoke (5 runs)', 'desktop smoke pdf-import (5 runs)',
                      'desktop smoke graph (5 runs)', 'desktop smoke link-edit (5 runs)', 'desktop smoke rename-sync (5 runs)',
                      'desktop smoke canvas (5 runs)'):
            s.item(label, None, 'no .NET SDK (dotnet not on PATH)')
        return s.close()
    notes = ROOT / 'notes'
    core_ev, ui_ev = ctx['ev'] / 'notescore_core', ctx['ev'] / 'notescore_ui'
    core_ev.mkdir(exist_ok=True)
    ui_ev.mkdir(exist_ok=True)
    # S5.0 (M3 A): the engine's test files, read only (the old relative ..\DspEngine does not exist next to C:\leaf)
    fixtures = ctx['cfg']['engine_fixtures'].get('path') or ''
    code, text = run([dotnet, 'build', str(notes / 'Notes.Core.Tests' / 'Notes.Core.Tests.csproj'), '-c', 'Release',
                      '-nologo', '-v', 'q'], log, cwd=ROOT, env=env, timeout=900)
    if code != 0:
        s.item('Notes.Core tests', False, 'build failed (exit %s)' % code)
    else:
        dll = notes / 'Notes.Core.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Notes.Core.Tests.dll'
        code, text = run([dotnet, str(dll), '--evidence', str(core_ev)] + (['--fixtures', fixtures] if fixtures else []),
                         log, cwd=ROOT, env=env, timeout=900)
        s.item('Notes.Core tests', code == 0, _dotnet_summary(text, 'NOTES CORE') or 'exit %s' % code)
    ok = True
    for proj in (notes / 'Notes.UI.Tests' / 'Notes.UI.Tests.csproj', notes / 'Notes.Desktop' / 'Notes.Desktop.csproj'):
        for cmd in (['restore', str(proj), '--locked-mode'],
                    ['build', str(proj), '-c', 'Release', '-nologo', '-v', 'q', '--no-restore']):
            if ok:
                code, text = run([dotnet] + cmd, log, cwd=ROOT, env=env, timeout=900)
                ok = code == 0
    if not ok:
        s.item('Notes.UI tests', False, 'restore / build failed (exit %s)' % code)
        s.item('desktop smoke (5 runs)', None, 'not built')
        s.item('desktop smoke pdf-import (5 runs)', None, 'not built')
        s.item('desktop smoke graph (5 runs)', None, 'not built')
        s.item('desktop smoke link-edit (5 runs)', None, 'not built')
        s.item('desktop smoke rename-sync (5 runs)', None, 'not built')
        s.item('desktop smoke canvas (5 runs)', None, 'not built')
        return s.close()
    dll = notes / 'Notes.UI.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Notes.UI.Tests.dll'
    code, text = run([dotnet, str(dll), '--evidence', str(ui_ev)], log, cwd=ROOT, env=env, timeout=1200)
    s.item('Notes.UI tests', code == 0, _dotnet_summary(text, 'NOTES UI') or 'exit %s' % code)
    if ctx['quick']:
        s.item('desktop smoke (5 runs)', None, '--quick')
        s.item('desktop smoke pdf-import (5 runs)', None, '--quick')
        s.item('desktop smoke graph (5 runs)', None, '--quick')
        s.item('desktop smoke link-edit (5 runs)', None, '--quick')
        s.item('desktop smoke rename-sync (5 runs)', None, '--quick')
        s.item('desktop smoke canvas (5 runs)', None, '--quick')
        return s.close()
    fx = ['-Fixtures', fixtures] if fixtures else []
    code, text = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                      str(notes / 'tools' / 'smoke_desktop.ps1'), '-Evidence', str(ui_ev)] + fx, log, cwd=ROOT, env=titled(env, '筆記'),
                     timeout=900)
    s.item('desktop smoke (5 runs)', code == 0, _dotnet_summary(text, 'DESKTOP SMOKE') or 'exit %s' % code)
    # NC N2: PDF import on 200 PDFs (S6.83i: written on the spot when the old engine test files are missing)
    code, text = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                      str(notes / 'tools' / 'smoke_desktop.ps1'), '-Evidence', str(ui_ev), '-Scenario', 'pdf-import'] + fx,
                     log, cwd=ROOT, env=titled(env, '筆記'), timeout=1500)
    s.item('desktop smoke pdf-import (5 runs)', None if code == 3 else code == 0,
           _dotnet_summary(text, 'DESKTOP SMOKE pdf-import') or 'exit %s' % code)
    # NC N4: relationship graph on 2,000 generated notes (NC-D7)
    code, text = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                      str(notes / 'tools' / 'smoke_desktop.ps1'), '-Evidence', str(ui_ev), '-Scenario', 'graph'] + fx,
                     log, cwd=ROOT, env=titled(env, '筆記'), timeout=1500)
    s.item('desktop smoke graph (5 runs)', code == 0, _dotnet_summary(text, 'DESKTOP SMOKE graph') or 'exit %s' % code)
    # NC N3: edit text and type [[ with 2,000 notes indexed; rename one note linked from 50 others (writes throw-away notes only)
    for scenario in ('link-edit', 'rename-sync'):
        code, text = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                          str(notes / 'tools' / 'smoke_desktop.ps1'), '-Evidence', str(ui_ev), '-Scenario', scenario] + fx,
                         log, cwd=ROOT, env=titled(env, '筆記'), timeout=1500)
        s.item('desktop smoke %s (5 runs)' % scenario, code == 0,
               _dotnet_summary(text, 'DESKTOP SMOKE ' + scenario) or 'exit %s' % code)
    # NC N5: whiteboard of 500 cards + 800 lines with 50 pages of the engine's 33-page test PDF; exit 3 = PDF missing (NOT_RUN)
    code, text = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                      str(notes / 'tools' / 'smoke_desktop.ps1'), '-Evidence', str(ui_ev), '-Scenario', 'canvas'] + fx,
                     log, cwd=ROOT, env=titled(env, '筆記'), timeout=1500)
    s.item('desktop smoke canvas (5 runs)', None if code == 3 else code == 0,
           _dotnet_summary(text, 'DESKTOP SMOKE canvas') or 'exit %s' % code)
    return s.close()


RETIRED_PYTHON_MAPS = ('S5_3A_PYTHON_MAP.json', 'S5_3B_PYTHON_MAP.json')
RETIRED_PYTHON_FOLDERS = ('algo', 'dsp_core', 'tests/legacy_pymupdf')


def retired_python_present():
    """S5.3a / S5.3b: the retired files (each map's retire and move rows, and the test files whose rows are all
    retired) and the retired folders that are in the repository again.  A missing map is an error, not a pass."""
    paths = set()
    for name in RETIRED_PYTHON_MAPS:
        plan = json.loads((ROOT / '_handoff' / name).read_text(encoding='utf-8'))
        paths |= {f['path'] for f in plan['files'] if f['action'] in ('retire', 'move')}
        actions = {}
        for row in plan['tests']:
            if row['kind'] != 'cs':
                actions.setdefault(row['file'], set()).add(row['action'])
        paths |= {path for path, kinds in actions.items() if kinds == {'retire'}}
    present = sorted(path for path in paths if (ROOT / path).exists())
    present += [folder + '/' for folder in RETIRED_PYTHON_FOLDERS if (ROOT / folder).exists()]
    return present


# --------------------------------------------------------------------- 1c. DuplexScanPDF shell (S4.0)
CONTRACTS_ITEM = 'Leaf.Contracts.Tests (K1-K9)'   # S6.1 (X9 A): the shared contracts of the V5.5 plan's F1
REGISTRY_ITEM = 'Leaf.Registry.Tests (R1-R17)'   # VW0a (W8 A): R17 version 13; S6.2 (Y9 A): the project registry of the V5.5 plan's F2; S6.10 (X9 A): R13; S6.15 (K9 A): R14; S6.24 (N6 A): R15; S6.25 (C5 A): R16
ARTIFACTS_ITEM = 'Leaf.Artifacts.Tests (A1-A13)'   # S6.3 (Z9 A): sources and artifacts of the V5.5 plan's F3
TASKS_ITEM = 'Leaf.Tasks.Tests (J1-J12)'   # S6.4 (Q9 A): the task core of the V5.5 plan's F4
BLOCKS_ITEM = 'Leaf.Blocks.Tests (BC1-BC20)'   # S6.5 (B9 A): the block notes of the V5.5 plan's F5; S6.15 (K9 A): BC13-BC18; S6.16: BC19; S6.35: BC20
SEARCH_ITEM = 'Leaf.Search.Tests (SR1-SR15)'   # S6.6 (G9 A): the knowledge search of the V5.5 plan's F6
TOOLS_ITEM = 'Leaf.Tools.Tests (TL1-TL20)'   # S6.7 (P9 A): the tool bus of the V5.5 plan's F7; S6.18 (V9 A): TL15-TL18
AGENTS_ITEM = 'Leaf.Agents.Tests (AG1-AG14)'   # S6.8 (H9 A): handoffs and agents of the V5.5 plan's F8
WORKSPACE_ITEM = 'Leaf.Workspace.Tests (WS1-WS139)'   # VW0b (W9, W12 A): WS138-WS139 where a file is; VW0a (W3, W7 A; W1, W2, W4, W5, W8 A): WS130 the 畫布 record, WS131-WS137 the file IDs; S6.83w (P1-P7, Q1-Q6 A): WS112-WS117 the project sync; S6.9 (W9 A): the service of the 專案 page (F9); S6.10 (X9 A): WS13-WS24; S6.11 (E9 A): WS25-WS34; S6.12 (G9 A): WS35-WS44; S6.14 (J9 A): WS45-WS56; S6.15 (K9 A): WS57-WS62; S6.16 (U10 A): WS63-WS70; S6.17 (O9 A): WS71-WS80; S6.18 (V9 A): WS81-WS86; S6.19 (A9 A): WS87-WS94 audio; S6.21 (E10 A): WS95-WS97; S6.24 (N6 A): WS98-WS101 cancelling a source; S6.25 (C5 A): WS102-WS104 archived projects; S6.38 (U6 A): WS108-WS109 uploads; S6.39 (S6 A): WS110 Skills; S6.40 (W6 A): WS111 the terminal folder
WORKER_ITEM = 'Leaf.Worker.Tests (LW1-LW12)'   # S6.13 (B9 A): the local worker
ENGINE_ITEM = 'Leaf.Tools.Engine.Tests (EN1-EN8)'   # S6.13 (B9 A): the engine tool, with the real engine (none -> NOT_RUN)
STEM_ITEM = 'LeafStem.Tests (121 from Leaf Stem, ST1-ST15)'   # S6.77: ST15 programs held still until they are in their job; S6.60 (F5 A): the services from Leaf Stem v5.4.0; what became of its 227 tests: _handoff/S6_60_STEM_TEST_MAP.json
BRIDGE_ITEM = 'Leaf.Bridge.Tests (BR1-BR36)'   # S6.34 (H7 A): the bridge to Leaf Chat
CANVAS_ITEM = 'canvas preview (WebView2, real window)'   # S6.49 (W1-W2 A): tools/smoke_canvas.py; no runtime -> NOT_RUN
DOCK_ITEM = 'window dock (two real windows)'   # S6.82 (K8 A): tools/smoke_dock.py
QUICKEDIT_ITEM = 'quick edit window (real window)'   # S6.82b (E5 A): tools/smoke_quickedit.py
PROJCANVAS_ITEM = 'project canvas smoke (5 runs)'   # VW2a: tools/smoke_projcanvas.py, the 專案畫布 in the real window
AIMANAGER_ITEM = 'AI task manager (real window)'   # S6.82c (spec 7): tools/smoke_aimanager.py
MEDIA_ITEM = 'media player (WebView2, real window)'   # S6.81 (M1 A): tools/smoke_media.py; no runtime -> NOT_RUN
DICTATION_ITEM = 'speech recognition (Windows SAPI, WAV file)'   # S6.50 (V6 A): tools/smoke_dictation.py; no voice/recognizer -> NOT_RUN
SHELL_DEBUG_ITEM = 'Shell.Tests, Debug build (T645: the developer token)'   # S6.65 (H4 A): what only a Debug build has
SHELL_TESTS_ITEM = 'Shell.Tests (T1-T729)'   # (the label stays: tests/test_run_suite_leaf.py names it) S6.83h: T789-T798 檢視選項, S6.83i: T799 測試類別, the two panes, the boxes, 副檔名, the left pane, its menus, 複製路徑, 終端機, 問 AI, 加到筆記; S6.83g: T784-T788 Ctrl+N windows, the box that selects, the standard keys, 取消復原 and the line that fades away; S6.83f: T776-T783 menus as Windows has them, Windows' 新增 list, 復原, the command bar, renaming on the row and dragging; S6.83e: T769-T775 the 檔案總管's double click, 新增, right-click menus and 永久刪除; S6.83d: T766-T768 choosing a folder when pairing and in 範圍; S6.83b-fix: T765 the AI task manager's opened row and 最後一次; S6.83b: T762-T764 AI programs propose changes of files, AI 提案 in the workbench; S6.82c: T745-T753 the AI task manager, the small window, the bell; S6.82b: T740-T744 registering in AI programs, the right-click menu, 快速編輯; S6.82: T730-T739 the AI programs' pipe and the dock; S6.81: T726-T729 PDF (pages, 搜尋, 這頁的文字, 目錄, what is not shown) and sound or video in the workbench; S6.80: T720-T725 the viewers (Hex, .gguf, .zip, .mat, Office, pictures); S6.79: T715-T719 the notebook and the Pythons of the computer; S6.78: T710-T714 the language list, 元件, asking to go online, the layout, room in 設定 and on the home page; S6.77: T706-T709 fixes before Phase 4; S6.76: T699-T705 the Python session of the workbench; S6.75: T692-T698 language servers, the built-in analysis and the input method in the editor; S6.74: T685-T691 測試 in the workbench; S6.73: T679-T684 Git in the workbench; S6.72: T674-T678 the terminal; S6.71: T672-T673 the test kit's folders really are the kit's; S6.70: T669-T671 cards with the keyboard, reasons, 等你回答, /guide; S6.69: T666-T668 上一頁／下一頁, the mark, folding the chat side bar, Ctrl+B; S6.68: T664-T665 Leaf Chat's kept answers and long side-by-side turns; S6.61: T599-T611 the workbench; S6.64: T655-T659 two columns, the second window, 葉紙／苔蘚; S6.67: T660-T663 Leaf Chat's title bar, node rail and long conversations; S6.65 (H4 A): T640-T647 Leaf's models and their downloads; S6.66: T648-T654 the voice conversation; S6.9 (W9 A): T311-T322 are the 專案 page; S6.10 (X9 A): T323-T332 its files; S6.11 (E9 A): T333-T342 the note editor; S6.12 (G9 A): T343-T352 the 工作流程 tab; S6.13 (B9 A): T353-T360 the local worker; S6.14 (J9 A): T361-T370 the first end-to-end path; S6.15 (K9 A): T371-T378 links between notes; S6.16 (U10 A): T379-T386 inserting files; S6.17 (O9 A): T387-T394 Office files; S6.18 (V9 A): T395-T400 Office export; S6.19 (A9 A): T401-T408 audio in notes; S6.20 (R9 A): T409-T414 Leaf Studio name and data folders; S6.21 (E10 A): T415-T424 the file explorer; S6.22 (Q4 A): T425-T427 tooltips and the collection rail; S6.23 (H5 A): T428-T433 the explorer with projects and Windows; S6.24 (N6 A): T434-T437 cancelling a source; S6.25 (C5 A): T438-T441 safe replace and archived projects; S6.26 (U6 A): T442-T445 the workspace entry and its tabs; S6.27 (V7 A): T446-T450 the layout of the 專案 page; S6.28 (P8 A): T451-T460 檔案總管 and 專案 as one page; S6.29 (F7 A): T461-T465 one notes list; S6.30 (G7 A): T466-T471 one search and one 最近; S6.31 (H4 A): T472-T476 list pictures, text levels and text size; S6.34 (H7 A): T489-T495 the bridge to Leaf Chat; S6.35 (Q6 A): T496-T500 its drafts and proposals; S6.38 (U6 A): T507-T509 pictures and PDFs; S6.39 (S6 A): T510 project Skills; S6.40 (W6 A): T511 在終端機開啟; S6.41 (T7 A): T512 ④ 翻譯 for Leaf Chat; S6.42 (Z9 A): T513-T518 Leaf Chat on the home page; S6.43 (LC10 A): T519-T525 Leaf Chat's own features; S6.44 (V9 A): T526-T532 Leaf WebUI V10's home page


def section_shell(ctx):
    """The one-window shell: T1-T626, T640-T654, the retired-Python check (S5.3a, S5.3b), the retirement checks and (S6.1) the
    shared contracts' K1-K9, (S6.2) the project registry's R1-R14, (S6.3) the artifact store's A1-A13, (S6.4) the
    task core's J1-J12, (S6.5) the block notes' BC1-BC20 and (S6.6) the knowledge search's SR1-SR13.
    Shell.Tests uses headless Avalonia and
    packages from the local cache, --locked-mode) and the real-window smoke (5 runs, longest UI-thread gap < 1.5 s).
    No .NET SDK -> NOT_RUN.  --quick: no smoke."""
    s = Section('shell')
    env = throwaway_env(ctx['work'] / 'shell_appdata')
    env.pop('DSP_UI_LANGUAGE', None)
    log = ctx['ev'] / 'shell.log'
    shell_ev = ctx['ev'] / 'shell'
    shell_ev.mkdir(exist_ok=True)
    # S5.3a (U1/U3 A): the algorithm Python and its tests (algo_worker P1-P16, T197) left the repository; their
    # checks are C# tests now (T199-T218, T221, T284-T300; _handoff/S5_3A_PYTHON_MAP.json).  S5.3b (U9/U10 A): the
    # rest of the repository's Python (dsp_core, the engine / PDF Studio / translation modules, tests/legacy_pymupdf)
    # left too (T301-T310; _handoff/S5_3B_PYTHON_MAP.json).  This item checks that none of the retired files came back.
    present = retired_python_present()
    s.item('S5.3 retired Python absent', not present,
           'present: ' + ', '.join(present) if present else 'none of the retired files is in the repository')
    def retire_test(test):
        if test == 'T196' and ctx['quick']:
            s.item(test, None, '--quick: no real-window smoke')
            return
        code, text = run([sys.executable, str(ROOT / 'tools/test_s47_retire.py'), '--only', test,
                          '--work', str(ctx['work'])], log, cwd=ROOT, env=env, timeout=300)
        s.item(test, code == 0, text.strip())
    retire_test('T198')
    dotnet = shutil.which('dotnet')
    if not dotnet:
        for label in (SHELL_TESTS_ITEM, SHELL_DEBUG_ITEM, 'Imaging.Tests (I1-I28, E1, P1-P2)', 'Collection.Tests (C1-C20, P1-P4, R1-R11, E1-E12, W1-W11, X1-X11)', CONTRACTS_ITEM, REGISTRY_ITEM, ARTIFACTS_ITEM, TASKS_ITEM, BLOCKS_ITEM, SEARCH_ITEM, TOOLS_ITEM, AGENTS_ITEM, WORKSPACE_ITEM, WORKER_ITEM, BRIDGE_ITEM, STEM_ITEM, ENGINE_ITEM, 'shell smoke (5 runs)', PROJCANVAS_ITEM, CANVAS_ITEM, MEDIA_ITEM, DOCK_ITEM, QUICKEDIT_ITEM, AIMANAGER_ITEM, DICTATION_ITEM):
            s.item(label, None, 'no .NET SDK (dotnet not on PATH)')
        return s.close()
    app = ROOT / 'app'
    ok = True
    for proj in (app / 'Shell.Tests' / 'Shell.Tests.csproj', app / 'Shell.Desktop' / 'Shell.Desktop.csproj',
                 app / 'Imaging.Tests' / 'Imaging.Tests.csproj', app / 'Collection.Tests' / 'Collection.Tests.csproj',
                 app / 'Leaf.Contracts.Tests' / 'Leaf.Contracts.Tests.csproj',
                 app / 'Leaf.Registry.Tests' / 'Leaf.Registry.Tests.csproj',
                 app / 'Leaf.Artifacts.Tests' / 'Leaf.Artifacts.Tests.csproj',
                 app / 'Leaf.Tasks.Tests' / 'Leaf.Tasks.Tests.csproj',
                 app / 'Leaf.Blocks.Tests' / 'Leaf.Blocks.Tests.csproj',
                 app / 'Leaf.Search.Tests' / 'Leaf.Search.Tests.csproj',
                 app / 'Leaf.Tools.Tests' / 'Leaf.Tools.Tests.csproj',
                 app / 'Leaf.Agents.Tests' / 'Leaf.Agents.Tests.csproj',
                 app / 'Leaf.Workspace.Tests' / 'Leaf.Workspace.Tests.csproj',
                 app / 'Leaf.Worker.Tests' / 'Leaf.Worker.Tests.csproj',
                 app / 'Leaf.Bridge.Tests' / 'Leaf.Bridge.Tests.csproj',
                 app / 'LeafStem.Tests' / 'LeafStem.Tests.csproj',
                 app / 'Leaf.Tools.Engine.Tests' / 'Leaf.Tools.Engine.Tests.csproj'):
        for cmd in (['restore', str(proj), '--locked-mode'],
                    ['build', str(proj), '-c', 'Release', '-nologo', '-v', 'q', '--no-restore']):
            if ok:
                code, text = run([dotnet] + cmd, log, cwd=ROOT, env=env, timeout=900)
                ok = code == 0
    if not ok:
        s.item(SHELL_TESTS_ITEM, False, 'restore / build failed (exit %s)' % code)
        s.item(SHELL_DEBUG_ITEM, None, 'not built')
        s.item('Imaging.Tests (I1-I28, E1, P1-P2)', None, 'not built')
        s.item('Collection.Tests (C1-C20, P1-P4, R1-R11, E1-E12, W1-W11, X1-X11)', None, 'not built')
        s.item(CONTRACTS_ITEM, None, 'not built')
        s.item(REGISTRY_ITEM, None, 'not built')
        s.item(ARTIFACTS_ITEM, None, 'not built')
        s.item(TASKS_ITEM, None, 'not built')
        s.item(BLOCKS_ITEM, None, 'not built')
        s.item(SEARCH_ITEM, None, 'not built')
        s.item(TOOLS_ITEM, None, 'not built')
        s.item(AGENTS_ITEM, None, 'not built')
        s.item(WORKSPACE_ITEM, None, 'not built')
        s.item(WORKER_ITEM, None, 'not built')
        s.item(BRIDGE_ITEM, None, 'not built')
        s.item(STEM_ITEM, None, 'not built')
        s.item(ENGINE_ITEM, None, 'not built')
        s.item('shell smoke (5 runs)', None, 'not built')
        s.item(PROJCANVAS_ITEM, None, 'not built')
        s.item(CANVAS_ITEM, None, 'not built')
        s.item(MEDIA_ITEM, None, 'not built')
        s.item(DOCK_ITEM, None, 'not built')
        s.item(QUICKEDIT_ITEM, None, 'not built')
        s.item(AIMANAGER_ITEM, None, 'not built')
        s.item(DICTATION_ITEM, None, 'not built')
        return s.close()
    retire_test('T196')        # S5.0: after the restore (dotnet publish --no-restore needs obj/project.assets.json)
    tests = app / 'Shell.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.dll'
    ctx['shell_tests'] = tests
    # S5.1t (T2 A): the Tk answers (modes, s411 ... s415, s48b2, s51b, s51c) come from tests/reference; no Tk copy
    env.pop('LEAF_TK_ROOT', None)
    args = ['--category', ctx['category']] if ctx.get('category') else []          # S6.83i (I3 A)
    # S6.83l (the user 2026-12-26 「Split into two runs」): two processes, each with the 2,400 s limit it always had (the
    # whole run reached 2,390 s in S6.83k); part 2 writes the results of both. Every test runs once, as before.
    (shell_ev / 'results.part1.txt').unlink(missing_ok=True)
    code1, text1 = run([dotnet, str(tests), '--evidence', str(shell_ev), '--part', '1'] + args, log, cwd=ROOT, env=env, timeout=2400)   # S5.1e2 (user, 2026-11-27: A): T217 runs Python's 173 answers on the spot
    code, text = run([dotnet, str(tests), '--evidence', str(shell_ev), '--part', '2'] + args, log, cwd=ROOT, env=env, timeout=2400)
    said = next((l for l in reversed(text.splitlines()) if ' passed, ' in l), 'exit %s' % code)
    if code1 not in (0, 1):
        said += ' (part 1: exit %s)' % code1
    s.item(SHELL_TESTS_ITEM, code == 0 and code1 == 0, said)
    if ctx.get('category'):          # S6.83i (I3 A): --category runs that category's Shell tests and nothing else of this section
        s.notes.append('--category %s: only that category of Shell tests' % ctx['category'])
        return s.close()
    # S6.65: the same test in a Debug build (the Release build above must not hold the token's name; only fake tokens, no network)
    code, text = run([dotnet, 'build', str(app / 'Shell.Tests' / 'Shell.Tests.csproj'), '-c', 'Debug', '-nologo', '-v', 'q', '--no-restore'],
                     log, cwd=ROOT, env=env, timeout=900)
    if code == 0:
        code, text = run([dotnet, str(app / 'Shell.Tests' / 'bin' / 'Debug' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.dll'), '--only', 'T645-'],
                         log, cwd=ROOT, env=env, timeout=300)
    said = next((l for l in reversed(text.splitlines()) if ' passed, ' in l), 'exit %s' % code)
    s.item(SHELL_DEBUG_ITEM, code == 0 and said.startswith('1 passed'), said)
    imaging = app / 'Imaging.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Imaging.Tests.dll'
    models = Path(env['DSPDF_MODELS']) if env.get('DSPDF_MODELS') else ROOT / 'models'
    code, text = run([dotnet, str(imaging), '--evidence', str(shell_ev / 'imaging'),
                      '--bg-models', str(models / 'bg'), '--bg-work', str(ctx['work'] / 'imaging_bg')],
                     log, cwd=ROOT, env=env, timeout=900)
    s.item('Imaging.Tests (I1-I28, E1, P1-P2)', code == 0,
           next((l for l in reversed(text.splitlines()) if l.startswith('IMAGING TESTS')), 'exit %s' % code))
    # S4.1 ... S4.3c2: the Tk version's answers with their synthetic sources, frozen whole in tests/reference (S5.1t T7 A),
    # copied to the work folder (paths put back, engine fixtures copied from DSP_ENGINE_FIXTURES), then Dsp.Collection
    extra, problem = [], None
    for name, flag in COLLECTION_REFERENCES:
        try:
            folder = tk_reference.materialize(name, ctx['work'] / ('%s_reference' % name), ctx['cfg']['engine_fixtures'].get('path'),
                                              without_fixtures=True)          # S6.83i (I1): the tests that need them are NOT_RUN
        except (RuntimeError, OSError) as exc:
            problem = '%s: %s' % (name, exc)
            break
        extra += [flag, str(folder)]
        shutil.copy2(folder / 'reference.json', shell_ev / ('%s_reference.json' % name))
    if problem:
        s.item('Collection.Tests (C1-C20, P1-P4, R1-R11, E1-E12, W1-W11, X1-X11)', False, 'frozen reference: ' + problem)
    else:
        collection = app / 'Collection.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Collection.Tests.dll'
        code, text = run([dotnet, str(collection), '--evidence', str(shell_ev / 'collection')] + extra,
                         log, cwd=ROOT, env=env, timeout=1800)
        summary = next((l for l in reversed(text.splitlines()) if l.startswith('COLLECTION TESTS')), 'exit %s' % code)
        # a BLOCKED test (missing Tesseract) is not a pass: the item is PASS only with nothing failed and nothing blocked
        s.item('Collection.Tests (C1-C20, P1-P4, R1-R11, E1-E12, W1-W11, X1-X11)', code == 0 and ', 0 blocked' in summary, summary)
        # S6.83i (I1, the user 2026-12-25): the tests whose Tk answers were made from the old environment's files;
        # S6.83i2 gave them new answers (tests/fixtures/s83i2), so this shows only when those are missing
        not_run = [l.split(':', 1)[1].strip() for l in text.splitlines() if l.startswith('  not run:')]
        if not_run:
            s.item('Collection.Tests: answers made from the old environment', None,
                   '%d not run (舊環境已不存在，找不到 tests/fixtures/s83i2 的新答案): %s' % (len(not_run), ', '.join(not_run)))
    # S6.1 (X9 A): pure contracts, no engine and no user data; PASS only with every K test passed
    contracts = app / 'Leaf.Contracts.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Contracts.Tests.dll'
    code, text = run([dotnet, str(contracts), '--repo', str(ROOT), '--evidence', str(shell_ev / 'contracts')],
                     log, cwd=ROOT, env=env, timeout=300)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('CONTRACTS TESTS')), 'exit %s' % code)
    s.item(CONTRACTS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.2 (Y9 A): the project registry in temporary SQLite files (Windows' winsqlite3.dll); PASS only with every R test
    registry = app / 'Leaf.Registry.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Registry.Tests.dll'
    code, text = run([dotnet, str(registry), '--repo', str(ROOT), '--evidence', str(shell_ev / 'registry')],
                     log, cwd=ROOT, env=env, timeout=300)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('REGISTRY TESTS')), 'exit %s' % code)
    s.item(REGISTRY_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.3 (Z9 A): sources, artifacts and blobs in temporary folders; A8 kills its own child process at 4 fault points
    artifacts = app / 'Leaf.Artifacts.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Artifacts.Tests.dll'
    code, text = run([dotnet, str(artifacts), '--repo', str(ROOT), '--evidence', str(shell_ev / 'artifacts')],
                     log, cwd=ROOT, env=env, timeout=600)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('ARTIFACT TESTS')), 'exit %s' % code)
    s.item(ARTIFACTS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.4 (Q9 A): tasks in temporary folders; J4 races 2 child processes and 6 threads, J6 kills a child worker
    tasks = app / 'Leaf.Tasks.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Tasks.Tests.dll'
    code, text = run([dotnet, str(tasks), '--repo', str(ROOT), '--evidence', str(shell_ev / 'tasks')],
                     log, cwd=ROOT, env=env, timeout=600)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('TASK TESTS')), 'exit %s' % code)
    s.item(TASKS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.5 (B9 A): block notes in temporary folders; BC11 damages one of its own blobs
    blocks = app / 'Leaf.Blocks.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Blocks.Tests.dll'
    code, text = run([dotnet, str(blocks), '--repo', str(ROOT), '--evidence', str(shell_ev / 'blocks')],
                     log, cwd=ROOT, env=env, timeout=600)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('BLOCK TESTS')), 'exit %s' % code)
    s.item(BLOCKS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.6 (G9 A): knowledge search in temporary folders; SR11 builds 1000 notes and 1000 artifacts (a baseline only)
    search = app / 'Leaf.Search.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Search.Tests.dll'
    code, text = run([dotnet, str(search), '--repo', str(ROOT), '--evidence', str(shell_ev / 'search')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('SEARCH TESTS')), 'exit %s' % code)
    s.item(SEARCH_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.7 (P9 A): the tool bus in temporary folders; TL11 runs the local Tesseract like T201
    tools = app / 'Leaf.Tools.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Tools.Tests.dll'
    code, text = run([dotnet, str(tools), '--repo', str(ROOT), '--evidence', str(shell_ev / 'tools')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('TOOLS TESTS')), 'exit %s' % code)
    s.item(TOOLS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.8 (H9 A): plans, roles, QA and handoffs in temporary folders; AG13 is the MVP-C run (evidence agents_tests.json)
    agents = app / 'Leaf.Agents.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Agents.Tests.dll'
    code, text = run([dotnet, str(agents), '--repo', str(ROOT), '--evidence', str(shell_ev / 'agents')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('AGENTS TESTS')), 'exit %s' % code)
    s.item(AGENTS_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.9 (W9 A): the 專案 page's service in temporary folders; WS11 times 1000 projects and 1000 tasks (a baseline only)
    workspace = app / 'Leaf.Workspace.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Workspace.Tests.dll'
    code, text = run([dotnet, str(workspace), '--repo', str(ROOT), '--evidence', str(shell_ev / 'workspace')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('WORKSPACE TESTS')), 'exit %s' % code)
    s.item(WORKSPACE_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.13 (B9 A): the local worker with fake tools and a fake clock, in temporary folders
    worker = app / 'Leaf.Worker.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Worker.Tests.dll'
    code, text = run([dotnet, str(worker), '--repo', str(ROOT), '--evidence', str(shell_ev / 'worker')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('WORKER TESTS')), 'exit %s' % code)
    s.item(WORKER_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.34 (H7 A): the bridge to Leaf Chat, on named pipes with names of their own, in temporary folders
    bridge = app / 'Leaf.Bridge.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Bridge.Tests.dll'
    code, text = run([dotnet, str(bridge), '--repo', str(ROOT), '--evidence', str(shell_ev / 'bridge')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('BRIDGE TESTS')), 'exit %s' % code)
    s.item(BRIDGE_ITEM, code == 0 and ' 0 failed' in summary, summary)
    # S6.60 (F5 A): the services from Leaf Stem; folders are passed in, so nothing of the user's is touched. Uses Git and Python when there are any
    stem = app / 'LeafStem.Tests' / 'bin' / 'Release' / 'net10.0' / 'LeafStem.Tests.dll'
    code, text = run([dotnet, str(stem)], log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('STEM TESTS')), 'exit %s' % code)
    s.item(STEM_ITEM, code == 0 and ' 0 failed,' in summary and ' 136 total' in summary, summary)
    not_run = [l[8:] for l in text.splitlines() if l.startswith('NOT_RUN ')]
    if not_run:
        s.item('LeafStem.Tests: could not run on this computer', None, '%d: %s' % (len(not_run), '; '.join(not_run)))
    # S6.13 (B9 A): the engine tool with the real engine (engine\bin, read only); PDFs made in temporary folders.
    # Without the engine every EN test is NOT_RUN and so is the item (never a PASS, never a FAIL).
    engine = app / 'Leaf.Tools.Engine.Tests' / 'bin' / 'Release' / 'net10.0' / 'Leaf.Tools.Engine.Tests.dll'
    code, text = run([dotnet, str(engine), '--repo', str(ROOT), '--evidence', str(shell_ev / 'engine')],
                     log, cwd=ROOT, env=env, timeout=900)
    summary = next((l for l in reversed(text.splitlines()) if l.startswith('ENGINE TESTS')), 'exit %s' % code)
    if code == 0 and ' 0 passed, 0 failed, 8 not run' in summary:
        s.item(ENGINE_ITEM, None, summary)
    else:
        s.item(ENGINE_ITEM, code == 0 and ' 0 failed' in summary and ' 8 passed' in summary, summary)
    if ctx['quick']:
        s.item('shell smoke (5 runs)', None, '--quick')
        s.item(PROJCANVAS_ITEM, None, '--quick')
        s.item(CANVAS_ITEM, None, '--quick')
        s.item(MEDIA_ITEM, None, '--quick')
        s.item(DOCK_ITEM, None, '--quick')
        s.item(QUICKEDIT_ITEM, None, '--quick')
        s.item(AIMANAGER_ITEM, None, '--quick')
        s.item(DICTATION_ITEM, None, '--quick')
        return s.close()
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_shell.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--tests', str(tests.with_suffix('.exe')), '--evidence', str(shell_ev)], log, cwd=ROOT, env=titled(env, '外框'), timeout=1500)
    s.item('shell smoke (5 runs)', code == 0, _dotnet_summary(text, 'SHELL SMOKE') or 'exit %s' % code)
    # VW2a (spec 5): the 專案畫布 in the real window, 2,000 made-up files, in folders of its own (APPDATA and LOCALAPPDATA too);
    # the person's folders are checked unchanged afterwards. Automated: AUTOMATED_PASS_ONLY at most.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_projcanvas.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'projcanvas')], log, cwd=ROOT, env=titled(env, '專案'), timeout=1500)
    s.item(PROJCANVAS_ITEM, code == 0, _dotnet_summary(text, 'PROJECT CANVAS SMOKE') or 'exit %s' % code)
    # S6.49 (W1-W2 A): the Canvas preview in a real window: script runs, every request out is refused (a counting server on
    # 127.0.0.1 of the test's own; no internet). No WebView2 runtime: NOT_RUN. Automated: AUTOMATED_PASS_ONLY at most.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_canvas.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'canvas')], log, cwd=ROOT, env=titled(env, '聊天'), timeout=400)
    s.item(CANVAS_ITEM, None if code == 3 else code == 0, _dotnet_summary(text, 'CANVAS SELFTEST') or 'exit %s' % code)
    # S6.81 (M1 A): the 工作台's player plays a WAV it makes, jumps, and refuses every other request (a counting server on 127.0.0.1 of the
    # test's own; no internet). No WebView2 runtime: NOT_RUN. Automated: AUTOMATED_PASS_ONLY at most.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_media.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'media')], log, cwd=ROOT, env=titled(env, '工作台'), timeout=400)
    s.item(MEDIA_ITEM, None if code == 3 else code == 0, _dotnet_summary(text, 'MEDIA SELFTEST') or 'exit %s' % code)
    # S6.82 (K2, K8 A): the window dock with two real windows of the program (no other program started): side by side, follows,
    # goes back, ends when the other is maximized or closed. Automated: AUTOMATED_PASS_ONLY at most.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_dock.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'dock')], log, cwd=ROOT, env=titled(env, 'AI'), timeout=200)
    s.item(DOCK_ITEM, code == 0, _dotnet_summary(text, 'DOCK SELFTEST') or 'exit %s' % code)
    # S6.82b (E5 A): the 快速編輯 window, real, in folders of its own: edit, Ctrl+S, another program's change, closing asks.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_quickedit.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'quickedit')], log, cwd=ROOT, env=titled(env, 'AI'), timeout=200)
    s.item(QUICKEDIT_ITEM, code == 0, _dotnet_summary(text, 'QUICKEDIT SELFTEST') or 'exit %s' % code)
    # S6.82c (spec 7): the AI task manager and the small window, real, in a test kit's folders
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_aimanager.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'aimanager')], log, cwd=ROOT, env=titled(env, 'AI'), timeout=200)
    s.item(AIMANAGER_ITEM, code == 0, _dotnet_summary(text, 'AIMANAGER SELFTEST') or 'exit %s' % code)
    # S6.50 (V6 A): the real recognizer listens to a WAV file Windows' voice made (no microphone, no internet). No voice or recognizer: NOT_RUN.
    code, text = run([sys.executable, str(ROOT / 'tools' / 'smoke_dictation.py'),
                      '--exe', str(app / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'),
                      '--evidence', str(shell_ev / 'dictation')], log, cwd=ROOT, env=titled(env, '聊天'), timeout=200)
    s.item(DICTATION_ITEM, None if code == 3 else code == 0, _dotnet_summary(text, 'DICTATION SELFTEST') or 'exit %s' % code)
    return s.close()


# --------------------------------------------------------------------- 2. test_notes
def section_notes(ctx):
    s = Section('notes')
    root = Path(ctx['cfg']['test_notes'].get('root') or '')
    if not (root / 'src' / 'TestNotes.Wpf' / 'TestNotes.Wpf.csproj').is_file():
        s.item('test_notes source', None, 'not found: %s' % root)
        return s.close()
    if not shutil.which('dotnet'):
        s.item('.NET SDK', None, 'dotnet not on PATH')
        return s.close()
    env = throwaway_env(ctx['work'] / 'notes_appdata')
    env['DOTNET_CLI_HOME'] = str(ctx['work'] / 'notes_cli')
    log = ctx['ev'] / 'notes.log'
    copy = copy_source(root, ctx['work'] / 'notes')
    for name in ctx['cfg']['test_notes'].get('unit_projects', []):
        proj = copy / 'tests' / name / ('%s.csproj' % name)
        if not proj.is_file():
            s.item(name, False, 'project missing in the source')
            continue
        code, text = run(['dotnet', 'build', proj, '-c', 'Release', '--nologo', '-v', 'q'], log, env=env)
        if code != 0:
            s.item(name, False, 'build failed (see notes.log)')
            continue
        dll = copy / 'tests' / name / 'bin' / 'Release' / 'net10.0' / ('%s.dll' % name)
        code, text = run(['dotnet', dll], log, cwd=dll.parent, env=env, timeout=1800)
        not_run = [l for l in text.splitlines() if l.startswith('NOT_RUN:')]
        s.item(name, code == 0, ('NOT_RUN inside: %d' % len(not_run)) if not_run else '')
    proj = copy / 'src' / 'TestNotes.Wpf' / 'TestNotes.Wpf.csproj'
    code, _ = run(['dotnet', 'build', proj, '-c', 'Release', '--nologo', '-v', 'q'], log, env=env)
    out = copy / 'src' / 'TestNotes.Wpf' / 'bin' / 'Release' / 'net10.0-windows'
    exe = out / 'test_notes.exe'
    s.item('WPF Release build', code == 0 and exe.is_file(), exe if code == 0 else 'build failed')
    caps = out / 'bridge.capabilities.json'
    same = caps.is_file() and caps.read_bytes() == (copy / 'bridge.capabilities.json').read_bytes()
    s.item('bridge.capabilities.json in Release output', same, caps)
    if exe.is_file():
        ctx['notes_exe'] = exe
        ctx['notes_fixture'] = copy / 'tests' / 'TestNotes.DocumentCore.PdfAdapterTests' / 'Fixtures' / 'R2B0_TwoPage.pdf'
        ctx['notes_copy'] = copy
    if ctx['quick']:
        s.item('historical 28/28', None, '--quick')
    else:
        script = copy / 'scripts' / 'R5K-02-Historical.ps1'
        code, text = run(['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', script], log,
                         cwd=copy, env=env, timeout=3600)
        s.item('historical 28/28', code == 0 and '28/28 PASS' in text, 'exit %s' % code)
    return s.close()


# --------------------------------------------------------------------- 3. PDF Studio
def section_studio(ctx):
    s = Section('studio')
    cfg = ctx['cfg']['pdfstudio']
    src = Path(cfg.get('source') or '')
    if not (src / 'tests' / 'PDFStudio.Tests' / 'PDFStudio.Tests.csproj').is_file():
        s.item('PDF Studio source', None, 'not found: %s' % src)
        return s.close()
    if not shutil.which('dotnet'):
        s.item('.NET SDK', None, 'dotnet not on PATH')
        return s.close()
    env = throwaway_env(ctx['work'] / 'studio_appdata')
    env['DOTNET_CLI_HOME'] = str(ctx['work'] / 'studio_cli')
    env.pop('DOTNET_ROOT', None)                       # system runtime only (no private runtime)
    log = ctx['ev'] / 'studio.log'
    copy = copy_source(src, ctx['work'] / 'studio')
    gj = copy / 'global.json'
    if gj.is_file():                                   # copy only: SDK 10.0.402 pin -> any 10.0.4xx
        data = json.loads(gj.read_text(encoding='utf-8'))
        data.setdefault('sdk', {})['rollForward'] = 'latestPatch'
        gj.write_text(json.dumps(data), encoding='utf-8')
        s.notes.append('global.json in the copy: rollForward=latestPatch (original pins 10.0.402, disable)')
    for rel, donor in (cfg.get('missing_fixtures') or {}).items():
        if rel == 'note' or (copy / rel).exists():
            continue                                    # the component ships it: use its own
        donor = Path(donor)
        if donor.is_dir():
            shutil.copytree(donor, copy / rel)
            import hashlib
            h = hashlib.sha256()
            for f in sorted(p for p in donor.rglob('*') if p.is_file()):
                h.update(f.read_bytes())
            s.notes.append('%s missing in the source; copied from %s (%d files, content SHA-256 %s...)'
                           % (rel, donor, sum(1 for p in donor.rglob('*') if p.is_file()), h.hexdigest()[:16].upper()))
        else:
            s.notes.append('%s missing in the source and no donor at %s' % (rel, donor))
    outputs = {}
    for label, proj in (('tests', 'tests/PDFStudio.Tests/PDFStudio.Tests.csproj'),
                        ('worker', 'src/PDFStudio.Worker/PDFStudio.Worker.csproj')):
        p = copy / proj
        code, _ = run(['dotnet', 'restore', p, '--configfile', copy / 'NuGet.Config', '-v', 'q'], log, cwd=copy, env=env)
        if code == 0:
            code, _ = run(['dotnet', 'build', p, '-c', 'Release', '--no-restore', '--nologo', '-v', 'q'], log, cwd=copy,
                          env=env)
        out = p.parent / 'bin' / 'Release' / 'net10.0-windows' / 'win-x64'
        ok = code == 0 and (out / 'pdfium.dll').is_file()
        s.item('build %s' % label, ok, out if ok else 'restore/build failed (see studio.log)')
        if ok:                                          # as the official build.ps1 does
            import hashlib
            (out / 'pdfium.approved.sha256').write_text(
                hashlib.sha256((out / 'pdfium.dll').read_bytes()).hexdigest().upper(), encoding='ascii')
            if (copy / 'third-party').is_dir():
                shutil.copytree(copy / 'third-party', out / 'third-party', dirs_exist_ok=True)
            outputs[label] = out
    if 'tests' not in outputs or 'worker' not in outputs:
        return s.close()
    runner = outputs['tests'] / 'PDFStudio.Tests.exe'
    worker = outputs['worker'] / 'PDFStudio.Worker.exe'
    candidate = Path(cfg.get('candidate_worker') or '')
    for mode in cfg.get('modes', []):
        ev = ctx['ev'] / ('studio' + mode.replace('-', '_'))
        if mode == '--quick':
            args = [copy / 'tests' / 'fixtures', ev]
        elif mode == '--security-wp4b':
            if not candidate.is_file():
                s.item(mode, None, 'candidate Worker not found: %s' % candidate)
                continue
            args = [copy, ev, candidate]
        else:
            args = [copy, ev, worker]
        code, text = run([runner, mode] + args, log, cwd=outputs['tests'], env=env, timeout=1800)
        s.item(mode, code == 0, 'exit %s; evidence %s' % (code, ev.name))
    return s.close()


# --------------------------------------------------------------------- 4. DspEngine
def section_engine(ctx):
    s = Section('engine')
    src = Path((ctx['cfg'].get('engine') or {}).get('source') or '')
    if not (src / 'DspEngine.slnx').is_file():
        s.item('DspEngine source', None, 'not found: %s' % src)
        return s.close()
    if not shutil.which('dotnet'):
        s.item('.NET SDK', None, 'dotnet not on PATH')
        return s.close()
    env = throwaway_env(ctx['work'] / 'engine_appdata')
    env['DOTNET_CLI_HOME'] = str(ctx['work'] / 'engine_cli')
    # A3: the engine test starts the published 0.5.0 Worker (must refuse pdf-build); artifacts\ is not
    # copied, so the original is run in place (never written; the integrity section checks the folder)
    env['DSPENGINE_OLD_WORKER'] = str(src / 'artifacts' / 'worker' / '0.5.0' / 'DspEngine.Worker.exe')
    # A4: likewise the published 0.6.0 Worker must refuse Version 2 plans
    env['DSPENGINE_OLD_WORKER_A4'] = str(src / 'artifacts' / 'worker' / '0.6.0' / 'DspEngine.Worker.exe')
    # A5a: and the published 0.7.0 Worker must refuse the WM commands (ann-apply)
    env['DSPENGINE_OLD_WORKER_A5'] = str(src / 'artifacts' / 'worker' / '0.7.0' / 'DspEngine.Worker.exe')
    # A5d: and the published 0.8.1 Worker must refuse text-edit
    env['DSPENGINE_OLD_WORKER_A5D'] = str(src / 'artifacts' / 'worker' / '0.8.1' / 'DspEngine.Worker.exe')
    env['DSPENGINE_OLD_WORKER_A5B'] = str(src / 'artifacts' / 'worker' / '0.8.2' / 'DspEngine.Worker.exe')
    env['DSPENGINE_OLD_WORKER_A6'] = str(src / 'artifacts' / 'worker' / '0.8.3' / 'DspEngine.Worker.exe')
    # A6c: and the published 0.9.0 Worker must refuse a visible signature (an appearance picture)
    env['DSPENGINE_OLD_WORKER_A6C'] = str(src / 'artifacts' / 'worker' / '0.9.0' / 'DspEngine.Worker.exe')
    env.pop('DOTNET_ROOT', None)
    log = ctx['ev'] / 'engine.log'
    copy = ctx['work'] / 'engine'
    shutil.copytree(src, copy, ignore=lambda d, names: [n for n in names if n in ENGINE_COPY_SKIP])
    ps = ['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File']
    code, text = run(ps + [copy / 'tools' / 'build.ps1', '-Evidence', ctx['ev'] / 'engine_build'], log, cwd=copy, env=env)
    tests = ctx['ev'] / 'engine_build' / 'tests' / 'results.json'
    summary = next((l.strip() for l in text.splitlines() if 'PASS ->' in l), '')
    s.item('offline build + DspEngine.Tests', code == 0 and 'BUILD RESULT: PASS' in text and _status(tests) == 'PASS',
           summary or 'exit %s (see engine.log)' % code)
    if code != 0:
        return s.close()
    artifacts = ctx['work'] / 'engine_artifacts'
    code, text = run(ps + [copy / 'tools' / 'publish.ps1', '-Output', artifacts], log, cwd=copy, env=env)
    folders = sorted((artifacts / 'worker').glob('*')) if (artifacts / 'worker').is_dir() else []
    s.item('publish self-contained Worker', code == 0 and len(folders) == 1, folders[0].name if folders else 'exit %s' % code)
    if not folders:
        return s.close()
    ok, detail = verify_engine_manifest(folders[0], copy / 'third-party' / 'PDFium' / 'pdfium.approved.sha256')
    s.item('worker.manifest.json verified', ok, detail)
    runner = copy / 'tests' / 'DspEngine.Tests' / 'bin' / 'Release' / 'net10.0' / 'win-x64' / 'DspEngine.Tests.exe'
    worker = folders[0] / 'DspEngine.Worker.exe'
    ev = ctx['ev'] / 'engine_published'
    code, text = run([runner, copy / 'tests' / 'fixtures', ev, worker], log, cwd=runner.parent, env=env)
    s.item('DspEngine.Tests vs published Worker', code == 0 and _status(ev / 'results.json') == 'PASS',
           next((l.strip() for l in text.splitlines() if 'PASS ->' in l), 'exit %s' % code))
    if ok:
        ctx['engine_worker'] = worker
    # S5.3b (U13 A): the 8 "parity ... vs engine" items are gone.  They compared the engine with the retired Python
    # (PyMuPDF writers, tests/legacy_pymupdf, engine_client); 7 of their test files (test_engine_parity_s3, s4, a1,
    # a2, a3, a5, a6) were never in Leaf (not moved in S5.0), and a4 needed engine_client and legacy_pymupdf.
    return s.close()


def _status(results):
    try:
        return json.loads(Path(results).read_text(encoding='utf-8-sig')).get('status')
    except (OSError, ValueError):
        return None


def verify_engine_manifest(folder, approval):
    """-> (ok, detail): every file listed with its size and SHA-256, nothing extra, approved PDFium, self-contained."""
    import hashlib
    folder = Path(folder)
    try:
        man = json.loads((folder / 'worker.manifest.json').read_text(encoding='utf-8-sig'))
    except (OSError, ValueError) as exc:
        return False, 'manifest unreadable: %s' % exc
    listed = {f['path']: f for f in man.get('files', [])}
    actual = {str(p.relative_to(folder)).replace(os.sep, '/') for p in folder.rglob('*') if p.is_file()}
    actual.discard('worker.manifest.json')
    if set(listed) != actual:
        return False, 'file set differs: %s' % ', '.join(sorted(set(listed) ^ actual)[:5])
    for rel, f in listed.items():
        p = folder / rel
        if p.stat().st_size != f.get('size') or hashlib.sha256(p.read_bytes()).hexdigest().upper() != str(f.get('sha256')).upper():
            return False, 'hash/size mismatch: %s' % rel
    approved = Path(approval).read_text(encoding='ascii').strip().upper()
    if str(man.get('pdfiumSha256', '')).upper() != approved or str(listed.get('pdfium.dll', {}).get('sha256', '')).upper() != approved:
        return False, 'PDFium is not the approved build'
    if not man.get('selfContained'):
        return False, 'not self-contained'
    return True, '%d files, PDFium %s, engine %s' % (len(listed), man.get('pdfiumVersion'), man.get('engineVersion'))


# --------------------------------------------------------------------- 5. round trips
FLOW_B_PROGRAM = r'''using System.Security.Cryptography;
using TestNotes.DocumentCore;
var pdf = args[0]; var pages = int.Parse(args[1]);
var inbox = DspHandoff.FromTestNotesDirectory;
Directory.CreateDirectory(inbox);
var id = DspHandoff.NewId();
var name = "s1_present_" + id[..8] + ".pdf";
var copy = Path.Combine(inbox, name);
File.Copy(pdf, copy);
var data = File.ReadAllBytes(copy);
var request = DspHandoff.MakeRequest(id, "present_pdf", name, data.Length, Convert.ToHexString(SHA256.HashData(data)),
    pages, "S1 present", DateTimeOffset.UtcNow);
var path = DspHandoff.RequestPath(inbox, id);
DspHandoff.WriteJsonAtomic(path, request);
Console.WriteLine(path);
'''

def _e2e_json(text):
    line = next((l for l in reversed(text.splitlines()) if l.startswith('E2E_JSON ')), '')
    return json.loads(line[9:]) if line else {}


def section_e2e(ctx):
    s = Section('e2e')
    # S5.1t (T3 A, user 2026-11-28): flow A and the capability file go through Leaf's own code (Shell.Tests
    # --e2e-flow-a / --e2e-capabilities = NotesBridge).  No Tk copy.  S5.3b (U12 A): the "PDF Studio Worker read-only
    # lists" item is gone (it tested the retired Python pdfstudio_bridge; Leaf has no PDF Studio, D152); the studio
    # section still tests PDF Studio itself.
    env = throwaway_env(ctx['work'] / 'e2e_appdata')
    env.pop('LEAF_TK_ROOT', None)
    log = ctx['ev'] / 'e2e.log'
    exe = ctx.get('notes_exe')
    if exe is None:                                    # --only e2e: the component's own Release output (read only)
        root = Path(ctx['cfg']['test_notes'].get('root') or '')
        cand = root / 'src' / 'TestNotes.Wpf' / 'bin' / 'Release' / 'net10.0-windows' / 'test_notes.exe'
        if cand.is_file():
            exe = cand
            ctx['notes_fixture'] = root / 'tests' / 'TestNotes.DocumentCore.PdfAdapterTests' / 'Fixtures' / 'R2B0_TwoPage.pdf'
    if exe is None:
        for label in ('flow A import_pdf', 'flow B present_pdf', 'capability file'):
            s.item(label, None, 'no test_notes build (舊環境已不存在：%s)' % (ctx['cfg']['test_notes'].get('root') or '?'))          # S6.83i (I1 A)
    elif shell_tests_dll(ctx, env, log) is None:
        for label in ('flow A import_pdf', 'capability file'):
            s.item(label, None if not shutil.which('dotnet') else False, 'Shell.Tests not built')
        s.item('flow B present_pdf (test_notes library -> Leaf --present)', *flow_b(ctx, env, log))
    else:
        dll = str(ctx['shell_tests'])
        data = Path(env['APPDATA']) / 'Leaf Studio'          # S6.20 (R5 A): was DuplexScanPDF
        code, text = run([shutil.which('dotnet'), dll, '--e2e-flow-a', exe, ctx['notes_fixture'], data], log, cwd=ROOT, env=env,
                         timeout=300)
        r = _e2e_json(text)
        s.item('flow A import_pdf (Leaf NotesBridge -> test_notes)', r.get('status') == 'SUCCESS', r)
        code, text = run([shutil.which('dotnet'), dll, '--e2e-capabilities', exe], log, cwd=ROOT, env=env, timeout=120)
        level = text.strip().splitlines()[-1] if text.strip() else ''
        s.item('capability file (Leaf NotesBridge.ReadCapabilities)', code == 0 and level == 'CAPABILITIES_DECLARED', level)
        s.item('flow B present_pdf (test_notes library -> Leaf --present)', *flow_b(ctx, env, log))
    return s.close()


HANDOFF_STATUSES = ('SUCCESS', 'CANCELLED', 'REJECTED', 'SOURCE_CHANGED', 'FAILED', 'TARGET_UNAVAILABLE')


def read_handoff_result(folder, hid):
    """S5.1t: <hid>.result.json when it is a valid result (the rule of Leaf's NotesHandoff.ReadResult: at most 64 KiB,
    schema dsp.handoff-result/1, the same id, a known status), else None.  Replaces the Tk copy's notes_handoff."""
    path = Path(folder) / ('%s.result.json' % hid)
    try:
        if path.stat().st_size > 64 * 1024:
            return None
        data = json.loads(path.read_text(encoding='utf-8-sig'))
    except (OSError, ValueError):
        return None
    ok = (isinstance(data, dict) and data.get('schema') == 'dsp.handoff-result/1' and data.get('handoff_id') == hid
          and data.get('status') in HANDOFF_STATUSES)
    return data if ok else None


def flow_b(ctx, env, log):
    """-> (ok, detail).  test_notes' DspHandoff writes the request; DuplexScanPDF answers it."""
    copy = ctx.get('notes_copy')
    if copy is None:                                   # never build inside the original folder (bin/obj)
        original = Path(ctx['cfg']['test_notes'].get('root') or '') / 'src' / 'TestNotes.DocumentCore'
        if original.is_dir():
            copy = ctx['work'] / 'notes_core_only'
            copy_source(original, copy / 'src' / 'TestNotes.DocumentCore')
    core = (copy or Path('-')) / 'src' / 'TestNotes.DocumentCore' / 'TestNotes.DocumentCore.csproj'
    if not core.is_file() or not shutil.which('dotnet'):
        return None, 'test_notes DocumentCore not available'
    proj = ctx['work'] / 'flowb'
    proj.mkdir(exist_ok=True)
    (proj / 'FlowB.csproj').write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>'
        '<Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup>'
        '<ProjectReference Include="%s" /></ItemGroup></Project>' % core, encoding='utf-8')
    (proj / 'Program.cs').write_text(FLOW_B_PROGRAM, encoding='utf-8')
    benv = dict(env, DOTNET_CLI_HOME=str(ctx['work'] / 'flowb_cli'))
    code, _ = run(['dotnet', 'build', proj / 'FlowB.csproj', '-c', 'Release', '--nologo', '-v', 'q'], log, env=benv)
    dll = proj / 'bin' / 'Release' / 'net10.0' / 'FlowB.dll'
    if code != 0 or not dll.is_file():
        return False, 'FlowB build failed'
    import fitz
    pdf = ctx['work'] / 'flowb_two_pages.pdf'
    doc = fitz.open()
    for n in (1, 2):
        doc.new_page().insert_text((72, 72), 'S1 flow B %d' % n)
    doc.save(str(pdf))
    doc.close()
    code, text = run(['dotnet', dll, pdf, 2], log, env=benv, timeout=120)
    request = text.strip().splitlines()[-1] if code == 0 and text.strip() else ''
    if not request or not Path(request).is_file():
        return False, 'no request written'
    # the request is <id>.handoff.json in from_test_notes; DuplexScanPDF answers <id>.result.json there
    request = Path(request)
    hid = request.name.split('.')[0]
    # S5.1a (user, 2026-11-26): Leaf answers the request, not the Tk program.  DSP_SHELL_DATA is the throwaway
    # APPDATA's Leaf Studio folder (S6.20; was DuplexScanPDF), where the notice is accepted, so Leaf's history,
    # algo work folder and notice stay in the throwaway profile too.
    leaf = ROOT / 'app' / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'
    if not leaf.is_file():
        return None, 'Leaf not built (app/Shell.Desktop Release)'
    # DSP_NOTES_DATA: Leaf's notes engine work folder, otherwise in the real %LOCALAPPDATA% (Leaf is killed at the end).
    lenv = dict(env, DSP_SHELL_DATA=str(Path(env['APPDATA']) / 'Leaf Studio'),
                DSP_NOTES_DATA=str(Path(env['LOCALAPPDATA']) / 'Leaf Studio' / 'notes'))
    proc = subprocess.Popen([str(leaf), '--present', str(request)], cwd=str(leaf.parent), env=lenv)
    result = None
    for _ in range(120):
        time.sleep(0.5)
        result = read_handoff_result(request.parent, hid)
        if result:
            break
    subprocess.run(['taskkill', '/PID', str(proc.pid), '/T', '/F'], capture_output=True)
    return (bool(result) and result.get('status') == 'SUCCESS'), {'status': (result or {}).get('status'),
                                                                   'code': (result or {}).get('code')}


# --------------------------------------------------------------------- main
def category_summary(ev):
    """S6.83i (I3 A): the Shell tests' results by category (results_by_category.txt), as report lines."""
    path = ev / 'shell' / 'results_by_category.txt'
    if not path.is_file():
        return []
    rows = [l.split('\t') for l in path.read_text(encoding='utf-8').splitlines() if l and l.count('\t') == 2 and 'passed' in l]
    return ['  Shell 測試依類別：'] + ['    %-22s %s, %s' % tuple(r) for r in rows]


def main(argv=None):
    try:
        return run_main(argv)
    finally:
        release_suite_lock()          # fix-tests G1


def run_main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument('--only', choices=SECTIONS, action='append')
    ap.add_argument('--quick', action='store_true')
    ap.add_argument('--no-wait', action='store_true', help='do not wait for an idle CPU')
    ap.add_argument('--keep', action='store_true', help='keep the throw-away build folder')
    ap.add_argument('--config', default=str(CONFIG))
    ap.add_argument('--category', help='S6.83i: only the Shell tests of one category, e.g. LeafStudio-筆記 (tests/categories.json)')
    a = ap.parse_args(argv)
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding='utf-8', errors='replace')    # the BAT switches the console to 65001
        except (AttributeError, ValueError):
            pass
    stamp = time.strftime('%Y%m%d_%H%M%S')
    ev = ROOT / 'evidence' / 'S1' / stamp
    ev.mkdir(parents=True, exist_ok=True)
    (ROOT / 'test_reports').mkdir(exist_ok=True)
    out = Out(ROOT / 'test_reports' / ('run_suite_%s.txt' % stamp))
    work = Path(tempfile.mkdtemp(prefix='LeafStudio-test-suite-'))
    cfg = load_config(a.config)
    ctx = {'cfg': cfg, 'ev': ev, 'work': work, 'quick': a.quick, 'category': a.category}
    wanted = a.only or list(DEFAULT_SECTIONS)
    if a.category:
        known = json.loads(CATEGORIES_FILE.read_text(encoding='utf-8'))['categories']
        name = a.category if a.category.startswith('LeafStudio-') else 'LeafStudio-' + a.category
        if name not in known:
            ap.error('unknown category %s (one of %s)' % (a.category, ', '.join(known)))
        wanted = a.only or ['shell']
    # S5.0: the old repository is read only; what needs the Tk code uses one throw-away copy of it
    if cfg['engine_fixtures'].get('path'):
        os.environ['DSP_ENGINE_FIXTURES'] = cfg['engine_fixtures']['path']
    os.environ['LEAF_TK_SOURCE'] = cfg['tk_reference'].get('source') or ''
    tk_source = Path(os.environ['LEAF_TK_SOURCE']) if os.environ['LEAF_TK_SOURCE'] else None
    tk_before = listing(tk_source) if tk_source and tk_source.is_dir() else None
    # S5.1t (T1 A, T5 A), S5.2e: no section copies the old program; the Tk answers come from tests/reference
    os.environ.pop('LEAF_TK_ROOT', None)
    out.line('Leaf suite (S1) %s%s - sections: %s' % (stamp, ' --quick' if a.quick else '', ', '.join(wanted)))
    # fix-tests G1: --no-wait skips only the CPU check, never the lock
    out.line('Lock: %s' % take_suite_lock(say=lambda text: out.line('Lock: ' + text)))
    out.line('CPU: %s' % ('not checked (--no-wait)' if a.no_wait else wait_idle_cpu()))
    guarded = {k: v for k, v in (('test_notes', cfg['test_notes'].get('root')), ('pdfstudio', cfg['pdfstudio'].get('source')),
                                 ('engine', cfg['engine'].get('source')),
                                 ('pdfstudio worker', str(Path(cfg['pdfstudio'].get('candidate_worker') or '.').parent)))
               if v and Path(v).is_dir()}
    # the user's real profile folders too: a test must never reach them (.NET ignores APPDATA;
    # the first S1 try left two hand-off files there).  Using the programs meanwhile shows up here.
    # S5.1a: %LOCALAPPDATA%\DuplexScanPDF too (Leaf's notes engine work folder is there unless DSP_NOTES_DATA is set).
    # S6.20 (R9 A): and the two Leaf Studio folders (the old three stay checked: they are the user's backup)
    for label, env_name, sub in (('real %APPDATA%\\DuplexScanPDF', 'APPDATA', 'DuplexScanPDF'),
                                 ('real %LOCALAPPDATA%\\test_notes', 'LOCALAPPDATA', 'test_notes'),
                                 ('real %LOCALAPPDATA%\\DuplexScanPDF', 'LOCALAPPDATA', 'DuplexScanPDF'),
                                 ('real %LOCALAPPDATA%\\Leaf', 'LOCALAPPDATA', 'Leaf'),
                                 ('real %APPDATA%\\Leaf Studio', 'APPDATA', 'Leaf Studio'),
                                 ('real %LOCALAPPDATA%\\Leaf Studio', 'LOCALAPPDATA', 'Leaf Studio')):
        base = os.environ.get(env_name, '')
        if base and (Path(base) / sub).is_dir():
            guarded[label] = str(Path(base) / sub)
    before = {k: listing(v) for k, v in guarded.items()}
    # S6.9 (W2 A): the 專案 page makes %LOCALAPPDATA%\Leaf on first use; tests use temporary folders,
    # so when it is not there before the run it must still not be there after it
    leaf_real = Path(os.environ['LOCALAPPDATA']) / 'Leaf' if os.environ.get('LOCALAPPDATA') else None
    leaf_absent = leaf_real is not None and not leaf_real.exists()
    # S6.20 (R9 A): the same for the two Leaf Studio folders (only the program's first run makes them)
    studio_real = [Path(os.environ[v]) / 'Leaf Studio' for v in ('APPDATA', 'LOCALAPPDATA') if os.environ.get(v)]
    studio_absent = [p for p in studio_real if not p.exists()]
    t_all = time.monotonic()
    sections = []
    for name in SECTIONS:
        if name not in wanted:
            continue
        out.line('')
        out.line('=== %s ===' % SECTION_TITLES.get(name, name))
        t0 = time.monotonic()
        try:
            sec = globals()['section_' + name](ctx)
        except Exception as exc:                       # a crash in the runner is a FAIL, never a silent pass
            sec = Section(name)
            sec.item('runner', False, '%s: %s' % (type(exc).__name__, exc))
            sec.close()
        sec.seconds = round(time.monotonic() - t0, 1)
        for i in sec.items:
            out.line('  %-8s %-62s %s' % (i['result'], i['item'], i['detail']))
        for n in sec.notes:
            out.line('  note: %s' % n)
        out.line('  -> %s (%.0f s)' % (sec.verdict, sec.seconds))
        sections.append(sec)
    integrity = Section('integrity')
    for k, v in guarded.items():
        after = listing(v)
        changed = sorted(set(before[k].items()) ^ set(after.items()))
        integrity.item('%s folder unchanged' % k, not changed, '%d files' % len(after) if not changed
                       else 'changed: %s' % ', '.join(sorted({c[0] for c in changed})[:5]))
    if leaf_absent:
        integrity.item('real %LOCALAPPDATA%\\Leaf not created', not leaf_real.exists(),
                       'absent' if not leaf_real.exists() else 'created: %s' % leaf_real)
    for p in studio_absent:
        integrity.item('real %s not created' % p, not p.exists(), 'absent' if not p.exists() else 'created: %s' % p)
    count, problems = tk_reference.verify_all()        # S5.1t (spec 3.2): the frozen Tk answers, file by file
    integrity.item('Tk 參考答案完整 (tests/reference 和 readback, MANIFEST.json SHA-256)', not problems,
                   '%d files' % count if not problems else 'changed: %s' % ', '.join(problems[:5]))
    # S5.1t (spec 3.4), S5.2e: no run makes a Tk copy (only tools/freeze_tk_reference.py, by hand)
    integrity.item('no Tk copy made', 'tk' not in ctx and not (work / 'tk').exists(),
                   'none' if 'tk' not in ctx else str(ctx.get('tk')))
    if tk_before is not None:
        after = listing(tk_source)
        changed = sorted(set(tk_before.items()) ^ set(after.items()))
        integrity.item('old repository %s unchanged' % tk_source, not changed, '%d files' % len(after) if not changed
                       else 'changed: %s' % ', '.join(sorted({c[0] for c in changed})[:5]))
    sections.append(integrity.close())
    out.line('')
    out.line('=== %s：component folders are never written ===' % SECTION_TITLES['integrity'])
    for i in integrity.items:
        out.line('  %-8s %-62s %s' % (i['result'], i['item'], i['detail']))
    verdicts = [s.verdict for s in sections]
    overall = 'FAIL' if 'FAIL' in verdicts else 'PASS'
    not_run = ['%s:%s' % (s.name, i['item']) for s in sections for i in s.items if i['result'] == 'NOT_RUN']
    total = round(time.monotonic() - t_all, 1)
    out.line('')
    out.line('=== Summary ===')
    for s in sections:
        out.line('  %-34s %s' % (SECTION_TITLES.get(s.name, s.name), s.verdict))
    for line in category_summary(ev):          # S6.83i (I3 A): the Shell tests by category
        out.line(line)
    if not_run:
        out.line('  NOT_RUN: %s' % '; '.join(not_run))
    out.line('SUITE RESULT: %s   (%.0f s; automated checks = AUTOMATED_PASS_ONLY at most)' % (overall, total))
    report = {'schema': 'dsp.suite-run/1', 'started': stamp, 'quick': a.quick, 'overall': overall, 'seconds': total,
              'sections': [{'name': s.name, 'verdict': s.verdict, 'seconds': s.seconds, 'items': s.items,
                            'notes': s.notes} for s in sections], 'not_run': not_run, 'evidence': str(ev),
              'uploaded': False}
    js = json.dumps(report, ensure_ascii=False, indent=1, default=str)
    (ROOT / 'test_reports' / ('run_suite_%s.json' % stamp)).write_text(js, encoding='utf-8')
    (ev / 'run_suite.json').write_text(js, encoding='utf-8')
    shutil.copy(out.fp.name, ev / 'run_suite.txt')
    out.fp.close()
    if a.keep:
        print('build folder kept: %s' % work)
    else:
        shutil.rmtree(work, ignore_errors=True)
    return 0 if overall == 'PASS' else 1


if __name__ == '__main__':
    raise SystemExit(main())
