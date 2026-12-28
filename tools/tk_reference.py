# -*- coding: utf-8 -*-
"""S5.1t (T2 A, T7 A; user 2026-11-28): the frozen Tk answers in tests/reference.

tools/freeze_tk_reference.py makes them once with a throw-away copy of the old program and writes
tests/reference/MANIFEST.json (the old program's commit, every file's size and SHA-256).  The tests read them through
verify() + materialize(): a missing, changed or added file is a failure, never a silently new answer.

Paths of the folder a reference was made in, and of the repository, were replaced by placeholders when frozen;
materialize() puts the new folder's path back (the same rule as Shell.Tests' FrozenTk).
"""
import hashlib
import json
import os
import re
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
REFERENCE = ROOT / 'tests' / 'reference'
MANIFEST = REFERENCE / 'MANIFEST.json'


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as fp:
        for block in iter(lambda: fp.read(1 << 20), b''):
            h.update(block)
    return h.hexdigest()


def variants(path, mark):
    """(placeholder, text) pairs for one path, the JSON-escaped form first."""
    raw = str(path)
    return [('@@%s_J@@' % mark, raw.replace('\\', '\\\\')), ('@@%s_F@@' % mark, raw.replace('\\', '/')), ('@@%s@@' % mark, raw)]


def put_placeholders(text, places):
    """places: [(mark, path)] -> text with every form of each path (any letter case) replaced."""
    for mark, path in places:
        for placeholder, form in variants(path, mark):
            text = re.sub(re.escape(form), lambda _m, p=placeholder: p, text, flags=re.IGNORECASE)
    return text


# Files a reference made from the engine's test fixtures are never frozen (CLAUDE.md 1.8: no engine files here).
# Plain copies are listed under "from_fixtures"; these are rebuilt from the fixtures the way the Tk script made them
# (s43c2_reference.py x9).  DSP_ENGINE_FIXTURES / suite_components.json engine_fixtures.path, read only.
def _pem_to_der(pem):
    import base64
    body = re.search(rb'-----BEGIN CERTIFICATE-----(.+?)-----END', pem, re.S).group(1)
    return base64.b64decode(b''.join(body.split()))


DERIVED = {
    'two.pem': lambda f: (f / 'a2-ca' / 'ca.pem').read_bytes() + b'\n' + (f / 'a2-ca' / 'signer-rsa.pem').read_bytes(),
    'self.der': lambda f: _pem_to_der((f / 'a2-ca' / 'self-signed.pem').read_bytes()),
    'self.cer': lambda f: _pem_to_der((f / 'a2-ca' / 'self-signed.pem').read_bytes()),
}


def derive(recipe, fixtures):
    return DERIVED[recipe](Path(fixtures))


def set_times(path, mtime_ns, ctime_ns):
    """The file's (or folder's) last-write and creation times back to what they were when frozen: the Tk answers
    record them (S4.13 history "created", S4.15 settings "updated"), and git or a copy would change them."""
    os.utime(path, ns=(mtime_ns, mtime_ns))
    if os.name != 'nt':
        return
    import ctypes
    from ctypes import wintypes
    k32 = ctypes.WinDLL('kernel32', use_last_error=True)
    k32.CreateFileW.restype = wintypes.HANDLE
    k32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                                wintypes.DWORD, wintypes.HANDLE]
    k32.SetFileTime.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p]
    k32.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = k32.CreateFileW(str(path), 0x0100, 0x7, None, 3, 0x02000000, None)   # FILE_WRITE_ATTRIBUTES, backup semantics
    if handle in (None, wintypes.HANDLE(-1).value):
        raise OSError(ctypes.get_last_error(), 'cannot open to set its time', str(path))
    try:
        created = ctypes.c_ulonglong(ctime_ns // 100 + 116444736000000000)
        if not k32.SetFileTime(handle, ctypes.byref(created), None, None):
            raise OSError(ctypes.get_last_error(), 'cannot set the creation time', str(path))
    finally:
        k32.CloseHandle(handle)


def restore_times(dest, entry):
    for rel, info in [*entry['files'].items(), *entry.get('from_fixtures', {}).items(), *entry.get('derived', {}).items()]:
        if 'mtime_ns' in info and (dest / rel).exists():
            set_times(dest / rel, info['mtime_ns'], info['ctime_ns'])
    for rel, (mtime_ns, ctime_ns) in sorted(entry.get('dir_times', {}).items(), key=lambda kv: -len(kv[0])):
        set_times(dest / rel if rel else dest, mtime_ns, ctime_ns)


def load_manifest():
    return json.loads(MANIFEST.read_text(encoding='utf-8'))


def verify(name, manifest=None):
    """-> list of problems of tests/reference/<name> against MANIFEST.json (empty: unchanged)."""
    manifest = manifest or load_manifest()
    entry = manifest.get('references', {}).get(name)
    if entry is None:
        return ['MANIFEST.json has no %s' % name]
    src = REFERENCE / name
    on_disk = {p.relative_to(src).as_posix() for p in src.rglob('*') if p.is_file()} if src.is_dir() else set()
    problems = []
    for rel, info in entry['files'].items():
        path = src / rel
        if rel not in on_disk:
            problems.append('missing ' + rel)
            continue
        on_disk.discard(rel)
        if path.stat().st_size != info['size'] or sha256(path) != info['sha256']:
            problems.append('changed ' + rel)
    problems += ['added ' + rel for rel in sorted(on_disk)]
    return problems


def verify_all():
    """-> (number of files checked, problems) for every frozen reference."""
    manifest = load_manifest()
    problems, count = [], 0
    for name, entry in manifest.get('references', {}).items():
        count += len(entry['files'])
        problems += ['%s: %s' % (name, p) for p in verify(name, manifest)]
    listed = set(manifest.get('references', {})) | {READBACK.name}
    for extra in sorted(p.name for p in REFERENCE.iterdir() if p.is_dir() and p.name not in listed):
        problems.append('folder not in MANIFEST.json: ' + extra)
    rb_count, rb_problems = verify_readback()
    return count + rb_count, problems + rb_problems


READBACK = REFERENCE / 'readback'                      # S5.2a: what the Tk program read back from Leaf's files


def verify_readback():
    """-> (number of files checked, problems) of tests/reference/readback against its own MANIFEST.json."""
    manifest_path = READBACK / 'MANIFEST.json'
    if not manifest_path.is_file():
        return 0, ['readback: no MANIFEST.json']
    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    if manifest.get('schema') != 'leaf.tk-readback/1':
        return 0, ['readback: unknown schema %r' % manifest.get('schema')]
    problems, count = [], 0
    tests = manifest.get('tests', {})
    for name, entry in tests.items():
        src = READBACK / name
        on_disk = {q.relative_to(src).as_posix() for q in src.rglob('*') if q.is_file()} if src.is_dir() else set()
        for rel, info in entry['files'].items():
            count += 1
            path = src / rel
            if rel not in on_disk:
                problems.append('readback/%s: missing %s' % (name, rel))
                continue
            on_disk.discard(rel)
            if path.stat().st_size != info['size'] or sha256(path) != info['sha256']:
                problems.append('readback/%s: changed %s' % (name, rel))
        problems += ['readback/%s: added %s' % (name, rel) for rel in sorted(on_disk)]
    for extra in sorted(q.name for q in READBACK.iterdir() if q.is_dir() and q.name not in tests):
        problems.append('readback: folder not in MANIFEST.json: ' + extra)
    return count, problems


def materialize(name, dest, fixtures=None, without_fixtures=False):
    """Checks tests/reference/<name>, copies it to dest (a new folder) with dest's path in place of the placeholders.
    without_fixtures: when the engine test fixtures are not there, the files made from them are left out (S6.83i,
    I1: the old environment C:\\DSPDF no longer exists; the tests that need them say so).  -> dest."""
    manifest = load_manifest()
    problems = verify(name, manifest)
    if problems:
        raise RuntimeError('frozen Tk answers %s differ from MANIFEST.json: %s' % (name, ', '.join(problems[:5])))
    entry = manifest['references'][name]
    dest = Path(dest)
    if dest.exists():
        raise RuntimeError('%s already exists' % dest)
    dest.mkdir(parents=True)
    for rel in entry.get('dirs', []):
        (dest / rel).mkdir(parents=True, exist_ok=True)
    places = [(placeholder, form) for mark, path in (('REF', dest), ('REPO', ROOT)) for placeholder, form in variants(path, mark)]
    for rel, info in entry['files'].items():
        src, to = REFERENCE / name / rel, dest / rel
        to.parent.mkdir(parents=True, exist_ok=True)
        if info.get('placeholders'):
            data = src.read_bytes()
            bom = data.startswith(b'\xef\xbb\xbf')
            text = data[3 if bom else 0:].decode('utf-8')
            for placeholder, form in places:
                text = text.replace(placeholder, form)
            to.write_bytes((b'\xef\xbb\xbf' if bom else b'') + text.encode('utf-8'))
        else:
            shutil.copyfile(src, to)
    if entry.get('from_fixtures') or entry.get('derived'):
        fixtures = Path(fixtures or '')
        if (not str(fixtures) or str(fixtures) == '.' or not fixtures.is_dir()) and without_fixtures:
            restore_times(dest, entry)
            return dest
        if not fixtures.is_dir():
            raise RuntimeError('%s needs the engine test fixtures (DSP_ENGINE_FIXTURES), not found: %s' % (name, fixtures))
        for rel, info in entry.get('from_fixtures', {}).items():
            src = fixtures / info['fixture']
            if sha256(src) != info['sha256']:
                raise RuntimeError('engine fixture %s is not the one frozen with %s' % (info['fixture'], name))
            (dest / rel).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dest / rel)
        for rel, info in entry.get('derived', {}).items():
            data = derive(info['recipe'], fixtures)
            if hashlib.sha256(data).hexdigest() != info['sha256']:
                raise RuntimeError('%s/%s rebuilt from the fixtures differs from the frozen one' % (name, rel))
            (dest / rel).parent.mkdir(parents=True, exist_ok=True)
            (dest / rel).write_bytes(data)
    restore_times(dest, entry)
    return dest
