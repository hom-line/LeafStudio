# -*- coding: utf-8 -*-
"""S6.83i (I3 A, the user 2026-12-25): writes tests/categories.json, the category (LeafStudio-<類別>) of every Shell test,
from the test names in app/Shell.Tests/Program.cs.  Run again after adding tests; a name already there keeps its category
(change one by hand in the file).  Rules: the segment tag of the name first, then words in it."""
from __future__ import annotations

import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'tests' / 'categories.json'
CATEGORIES = ['筆記', '聊天', 'PDF', '影像', '檔案總管', '工作台', '專案', 'AI', '設定', '外框']

SEGMENTS = [
    (r's69|s610|s612|s613|s614|s625|s627|s633', '專案'),
    (r's611|s615|s616|s617|s618|s619|s629|s631|s46\w*|s414\w*|s52b|s52c2b|s52d|s53a|r5|r6', '筆記'),
    (r's620|s622|s626|s630|s632|s669|s671|s677|s678|r1|r2|r3|r4|s413', '外框'),
    (r's621|s623|s624|s628|s683e|s683f|s683g|s683h', '檔案總管'),
    (r's683j|s683k|s683l', '筆記'),          # S6.83j (J10 A): the notes graph; S6.83k: code in notes
    (r's63[4-9]|s64\d|s65[0-7]|s666|s667|s668|s670|s683[no]', '聊天'),
    (r's658|s659|s413b|s415|s683[pqrstuvw]|v10[01]', '設定'),          # S6.83w: the projects sync; V1.0.0; V1.0.1 update screens
    (r's66[1-4]|s67[2-6]|s679|s680|s681|s683b|s683m', '工作台'),
    (r's665|s682\w*|s683|s683d', 'AI'),
    (r's411|s412|s53b', 'PDF'),
]
WORDS = [
    (r'-design-|-polish-|toolicon', '外框'),
    (r'chat|said-not|not-found', '聊天'),
    (r'ink|handwriting|handfont|glyph|notes?\b|note-', '筆記'),
    (r'restore|camera|background|\bbg\b|ocr|tesseract|algo|formula|native', '影像'),
    (r'collection|repair|edit|pdf|watermark|\bsign|translat|report|docinfo|shared-document', 'PDF'),
    (r'settings|language|sync|account|components', '設定'),
    (r'explorer|files?\b', '檔案總管'),
    (r'workbench|terminal|git|notebook', '工作台'),
    (r'project', '專案'),
]


def names():
    text = (ROOT / 'app' / 'Shell.Tests' / 'Program.cs').read_text(encoding='utf-8')
    found = re.findall(r'Run\("([^"]+)"', text)
    # names made in code: Run(T141Name, ...)
    for const in re.findall(r'Run\((T\d+Name),', text):
        for path in (ROOT / 'app' / 'Shell.Tests').glob('*.cs'):
            m = re.search(r'%s\s*=\s*"([^"]+)"' % const, path.read_text(encoding='utf-8'))
            if m:
                found.append(m.group(1))
    return list(dict.fromkeys(found))


def guess(name):
    parts = name.split('-')
    tag = parts[1] if len(parts) > 1 else ''
    for pattern, category in SEGMENTS:
        if re.fullmatch(pattern, tag):
            # a segment that mixed things: the words decide when they say so
            if category == '外框' and tag in ('s677', 's678', 's413'):
                for word, other in WORDS:
                    if re.search(word, name):
                        return other
            if tag == 's52c':
                break
            return category
    for pattern, category in WORDS:
        if re.search(pattern, name):
            return category
    return '外框'


def main():
    old = json.loads(OUT.read_text(encoding='utf-8'))['tests'] if OUT.exists() else {}
    tests = {n: old.get(n) or guess(n) for n in names()}
    data = {
        'note': 'S6.83i (I3 A): the category of each Shell test; the suite groups its report by them and --category runs one. '
                'Written by tools/make_test_categories.py (it keeps what is here); every test must have one (T799).',
        'categories': ['LeafStudio-' + c for c in CATEGORIES],
        'sections': {'dsp': 'PDF', 'notescore': '筆記', 'integrity': '外框', 'e2e': '筆記'},
        'tests': tests,
    }
    OUT.write_text(json.dumps(data, ensure_ascii=False, indent=1) + '\n', encoding='utf-8', newline='\n')
    counts = {c: sum(1 for v in tests.values() if v == c) for c in CATEGORIES}
    print(len(tests), 'tests:', ', '.join('%s %d' % kv for kv in counts.items()))


if __name__ == '__main__':
    main()
