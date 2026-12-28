"""Read-only: compare the old repo's tests with Leaf's (S5.2 R4 inventory).  A record since S5.2e (the legacy
section is gone).  Usage: py -3.12 tools/s52_legacy_inventory.py [<output .json>]"""
import ast, hashlib, json, re, sys
from pathlib import Path

OLD = Path(r'C:\DSPDF\DuplexScanPDF')
NEW = Path(r'C:\leaf')
leaf_mods = {p.stem for p in NEW.glob('*.py')} | {'algo.' + p.stem for p in (NEW / 'algo').glob('*.py')} | {p.stem for p in (NEW / 'algo').glob('*.py')}

def sha(p): return hashlib.sha256(p.read_bytes()).hexdigest()

def imports(p):
    try: tree = ast.parse(p.read_text(encoding='utf-8', errors='replace'))
    except SyntaxError: return set()
    out = set()
    for n in ast.walk(tree):
        if isinstance(n, ast.Import): out |= {a.name.split('.')[0] for a in n.names}
        elif isinstance(n, ast.ImportFrom) and n.module and n.level == 0: out.add(n.module.split('.')[0])
    return out

def count_tests(p):
    t = p.read_text(encoding='utf-8', errors='replace')
    return len(re.findall(r'^\s+def test_\w+', t, re.M)) or len(re.findall(r'^def test_\w+', t, re.M))

old_mods = {p.stem for p in OLD.glob('*.py')} | {p.stem for p in (OLD / 'algo').glob('*.py')} | {p.stem for p in (OLD / 'tools').glob('*.py')}
rows = []
for p in sorted((OLD / 'tests').glob('test_*.py')):
    n = NEW / 'tests' / p.name
    same = n.exists() and sha(n) == sha(p)
    local = imports(p) & old_mods
    non_leaf = sorted(local - leaf_mods)
    kind = '1-same-in-dsp' if same else ('2-leaf-modules-only' if not non_leaf else '3-uses-old-modules')
    rows.append({'file': p.name, 'tests': count_tests(p), 'kind': kind, 'in_leaf': n.exists(), 'old_modules': non_leaf})
summary = {}
for r in rows:
    s = summary.setdefault(r['kind'], [0, 0]); s[0] += 1; s[1] += r['tests']
print(json.dumps(summary, ensure_ascii=False))
mods = {}
for r in rows:
    for m in r['old_modules']: mods[m] = mods.get(m, 0) + 1
print('old modules used (files):', sorted(mods.items(), key=lambda x: -x[1])[:30])
for r in rows:
    if r['kind'] == '2-leaf-modules-only': print('  2:', r['file'], r['tests'], 'in leaf' if r['in_leaf'] else '')
if len(sys.argv) > 1:   # S5.2e (Q22 A): the output path is an argument (it was a fixed scratch folder)
    out = Path(sys.argv[1])
    out.write_text(json.dumps(rows, ensure_ascii=False, indent=1), encoding='utf-8')
