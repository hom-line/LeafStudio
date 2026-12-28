# -*- coding: utf-8 -*-
"""S5.1t (T2 A, T6 A, T7 A; user 2026-11-28): make the Tk answers once and freeze them in tests/reference.

    py -3.12 tools/freeze_tk_reference.py [--keep] [--max-mb 50]

Run only when the user asks (the old program changed).  The normal tests never run this.

1. A throw-away copy of the old program (tools/run_suite.py make_tk_copy; C:\\DSPDF stays read only).
2. The suite-level Tk scripts (s41, s42, s43, s43b, s43c, s43c2: the Collection.Tests folders, samples and answers
   together, T7 A) and Shell.Tests --freeze-tk (modes, s411 ... s415, s48b2, s51b, s51c).
3. Paths of the folder each one was made in and of this repository become placeholders; anything still naming the
   throw-away folders, the Tk copy or a user profile stops the freeze.  Engine files (engine/bin, the engine's test
   fixtures) and the DPAPI token s415 saves are never frozen.
4. tests/reference/<name>/... and MANIFEST.json (old program's commit, every file's size and SHA-256).  An existing
   tests/reference is moved to _to_delete/ first (never deleted).
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_suite as S          # noqa: E402
import tk_reference as R       # noqa: E402

SUITE_SCRIPTS = [('s41', ['-W', 'ignore']), ('s42', ['-X', 'utf8', '-W', 'ignore']), ('s43', ['-X', 'utf8', '-W', 'ignore']),
                 ('s43b', ['-X', 'utf8', '-W', 'ignore']), ('s43c', ['-X', 'utf8', '-W', 'ignore']),
                 ('s43c2', ['-X', 'utf8', '-W', 'ignore'])]
SHELL_NAMES = ['modes', 's411', 's412', 's413', 's413b', 's414a', 's414b', 's415', 's48b2', 's51b', 's51c']
# never frozen: the DPAPI token s415's Tk code saves (opens only for this Windows user; the check is --only legacy)
EXCLUDE = {'s415': ('token/',)}
SECRET_SUFFIXES = ('.pfx', '.p12', '.key', '.pem', '.cer', '.der', '.crt')
# made-up bytes the Tk script writes to test refusals (s43c2_reference.py x8 / x9): not keys, frozen as they are
NOT_KEYS = {('s43c2', 'src/big.pfx'): b'\x30' + b'\x00' * (64 * 1024),
            ('s43c2', 'src/fake.pem'): b'hello, this is not a certificate',
            ('s43c2', 'src/huge.pem'): b'-' * (256 * 1024 + 1)}
# built from the engine's test certificates: rebuilt from the fixtures when used (tk_reference.DERIVED)
DERIVED = {('s43c2', 'src/two.pem'): 'two.pem', ('s43c2', 'src/self.der'): 'self.der', ('s43c2', 'src/self.cer'): 'self.cer'}


def hashes_under(folder):
    out = {}
    if folder and Path(folder).is_dir():
        for p in Path(folder).rglob('*'):
            if p.is_file():
                out.setdefault(R.sha256(p), p)
    return out


def is_text(data):
    if b'\x00' in data:
        return False
    try:
        data.decode('utf-8')
        return True
    except UnicodeDecodeError:
        return False


def freeze_one(name, made, root, stage, engine_files, forbidden, fixtures):
    """made: the folder the reference was copied to; root: the folder it was made in.
    -> (manifest entry, findings)."""
    files, dirs, findings, excluded, from_fixtures, derived = {}, [], [], [], {}, {}
    places = [('REF', root), ('REPO', S.ROOT)]

    def times(rel):
        """(last write, creation) in ns of the file where it was made (the copy has a new creation time)."""
        st = os.stat(Path(root) / rel if (Path(root) / rel).exists() else made / rel)
        return st.st_mtime_ns, st.st_ctime_ns

    dir_times = {'': times('')}
    for p in sorted(made.rglob('*')):
        rel = p.relative_to(made).as_posix()
        if p.is_dir():
            dirs.append(rel)
            dir_times[rel] = times(rel)
            continue
        if any(rel.startswith(x) for x in EXCLUDE.get(name, ())) or '__pycache__' in rel.split('/'):
            excluded.append(rel)
            continue
        data = p.read_bytes()
        digest = R.sha256(p)
        if (name, rel) in DERIVED:
            recipe = DERIVED[(name, rel)]
            if not fixtures or R.derive(recipe, fixtures) != data:
                findings.append('%s/%s is not what %s rebuilds from the fixtures' % (name, rel, recipe))
            derived[rel] = dict(zip(('mtime_ns', 'ctime_ns'), times(rel)), recipe=recipe, sha256=digest)
            continue
        if digest in engine_files:
            source = Path(engine_files[digest])
            if fixtures and Path(fixtures) in source.parents:
                from_fixtures[rel] = dict(zip(('mtime_ns', 'ctime_ns'), times(rel)), fixture=source.relative_to(fixtures).as_posix(), sha256=digest)
            else:
                findings.append('%s/%s is an engine file (%s)' % (name, rel, source))
            continue
        if rel.lower().endswith(SECRET_SUFFIXES) and NOT_KEYS.get((name, rel)) != data:
            findings.append('%s/%s looks like a key or certificate file' % (name, rel))
        placeholders = False
        if is_text(data):
            text = data.decode('utf-8')
            new = R.put_placeholders(text, places)
            placeholders = new != text
            data = new.encode('utf-8')
        low = data.lower()
        for label, needle in forbidden:
            if needle.lower().encode('utf-8') in low:
                findings.append('%s/%s still names %s' % (name, rel, label))
        to = stage / name / rel
        to.parent.mkdir(parents=True, exist_ok=True)
        to.write_bytes(data)
        mtime_ns, ctime_ns = times(rel)
        files[rel] = {'size': len(data), 'sha256': R.sha256(to), 'placeholders': placeholders, 'mtime_ns': mtime_ns, 'ctime_ns': ctime_ns}
    kept = [d for d in dirs if not any(d.startswith(x.rstrip('/')) for x in EXCLUDE.get(name, ()))]
    entry = {'files': files, 'dirs': kept, 'dir_times': {d: list(dir_times[d]) for d in [''] + kept}}
    if excluded:
        entry['not_frozen'] = excluded
    if from_fixtures:
        entry['from_fixtures'] = from_fixtures
    if derived:
        entry['derived'] = derived
    return entry, findings


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--keep', action='store_true', help='keep the throw-away folder')
    ap.add_argument('--max-mb', type=float, default=50.0, help='stop when the frozen files are bigger (spec 3.2)')
    ap.add_argument('--reuse', help='a work folder kept by an earlier --keep run: check and freeze it again, make nothing')
    a = ap.parse_args()
    cfg = S.load_config()
    tk_source = Path(cfg['tk_reference'].get('source') or '')
    work = Path(a.reuse) if a.reuse else Path(tempfile.mkdtemp(prefix='leafFreeze_'))
    log = work / 'freeze.log'
    print('work folder:', work)
    if a.reuse:
        shutil.rmtree(work / 'stage', ignore_errors=True)
    tk = (work / 'tk') if a.reuse else S.make_tk_copy(cfg, work)
    if tk is None:
        print('no Tk repository at %s' % tk_source)
        return 2
    before = S.listing(tk_source)
    commit = subprocess.run(['git', '-C', str(tk_source), 'rev-parse', 'HEAD'], capture_output=True, text=True).stdout.strip()
    dirty = subprocess.run(['git', '-C', str(tk_source), 'status', '--porcelain'], capture_output=True, text=True).stdout.strip()
    env = S.throwaway_env(work / 'appdata')
    env['LEAF_TK_ROOT'] = str(tk)
    if cfg['engine_fixtures'].get('path'):
        env['DSP_ENGINE_FIXTURES'] = cfg['engine_fixtures']['path']
    made = {}
    for name, flags in SUITE_SCRIPTS:
        out = work / 'suite' / name
        if a.reuse:
            made[name] = (out, out)
            continue
        t0 = time.monotonic()
        code, text = S.run([sys.executable] + flags + [str(tk / 'tools' / ('%s_reference.py' % name)), str(out)], log, cwd=tk,
                           env=env, timeout=900)
        print('%-6s exit %s (%.0f s)' % (name, code, time.monotonic() - t0))
        if code != 0:
            print(text[-2000:])
            return 1
        made[name] = (out, out)
    dotnet = shutil.which('dotnet')
    tests = S.ROOT / 'app' / 'Shell.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.dll'
    if not dotnet or not tests.is_file():
        print('build Shell.Tests (Release) first')
        return 2
    shell_out = work / 'shell'
    code, text = (0, 'reused') if a.reuse else S.run([dotnet, str(tests), '--freeze-tk', str(shell_out)], log, cwd=S.ROOT, env=env, timeout=3600)
    print(text.strip()[-3000:])
    if code != 0:
        return 1
    for name in SHELL_NAMES:
        root = Path((shell_out / (name + '.root.txt')).read_text(encoding='utf-8').strip())
        made[name] = (shell_out / name, root)

    engine_files = {}
    for folder in (cfg['engine_fixtures'].get('path'), S.ROOT / 'engine' / 'bin'):   # a fixture match wins
        for k, v in hashes_under(folder).items():
            engine_files.setdefault(k, str(v))
    forbidden = [('the throw-away folder', str(work)), ('the Tk copy', str(tk)), ('the old repository', str(tk_source))]
    profile = os.environ.get('USERPROFILE', '')
    if profile:
        forbidden.append(('the user profile folder', profile))
    stage = work / 'stage'
    references, findings = {}, []
    for name, (folder, root) in made.items():
        entry, found = freeze_one(name, folder, root, stage, engine_files, forbidden, cfg['engine_fixtures'].get('path'))
        references[name] = entry
        findings += found
    total = sum(f['size'] for e in references.values() for f in e['files'].values())
    after = S.listing(tk_source)
    if after != before:
        findings.append('the old repository changed while freezing')
    print('frozen: %d references, %d files, %.1f MB' % (len(references), sum(len(e['files']) for e in references.values()), total / 1e6))
    for name, e in references.items():
        print('  %-6s %4d files %8.1f KB%s' % (name, len(e['files']), sum(f['size'] for f in e['files'].values()) / 1e3,
                                              '  (not frozen: %s)' % ', '.join(e['not_frozen']) if e.get('not_frozen') else ''))
    if findings:
        print('STOPPED (nothing written to tests/reference):')
        for f in findings[:40]:
            print('  ' + f)
        print('stage kept at', stage)
        return 3
    if total > a.max_mb * 1e6:
        print('STOPPED: %.1f MB is more than %.0f MB (spec 3.2: ask the user first); stage kept at %s' % (total / 1e6, a.max_mb, stage))
        return 3
    manifest = {'schema': 'leaf.tk-reference/1', 'made': time.strftime('%Y-%m-%d %H:%M:%S'),
                'tk_source': str(tk_source), 'tk_commit': commit, 'tk_worktree_clean': not dirty,
                'python': sys.version.split()[0], 'total_bytes': total,
                'placeholders': '@@REF@@ = the folder the answers are copied to; @@REPO@@ = this repository; '
                                '_J = JSON-escaped, _F = forward slashes',
                'references': references}
    (stage / 'MANIFEST.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=1) + '\n', encoding='utf-8', newline='\n')
    if R.REFERENCE.exists():
        old = S.ROOT / '_to_delete' / ('tests_reference_' + time.strftime('%Y%m%d_%H%M%S'))
        old.parent.mkdir(exist_ok=True)
        shutil.move(str(R.REFERENCE), str(old))
        print('old tests/reference moved to', old)
    shutil.copytree(stage, R.REFERENCE)
    count, problems = R.verify_all()
    print('tests/reference: %d files, check %s' % (count, 'OK' if not problems else problems[:5]))
    if not a.keep:
        shutil.rmtree(work, ignore_errors=True)
    return 0 if not problems else 1


if __name__ == '__main__':
    raise SystemExit(main())
