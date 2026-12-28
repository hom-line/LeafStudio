"""S5.1e2: the authored GlyphSense template data as JSON, for the C# recognizer (app/Dsp.Core/Handwriting).

Writes OUT (default app/Dsp.Core/Handwriting/GlyphTemplates.json): every table GlyphSense keeps in Python source --
GLYPHS (Latin, digits, math, lowercase, traditional Hanzi; in the dict's own order, which decides ties), the digit
and lowercase variants, the Hanzi parts and their relations, the structure variants and the confusable pairs.
Floats are written with repr (exact round trip).  The modules are imported from this worktree; nothing else is read.
"""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))


def paths(value):
    return [[[float(x), float(y)] for x, y in stroke] for stroke in value]


def main(out):
    import glyphsense_v79 as v79
    from glyphsense_discrimination_v795 import DIGIT_VARIANTS
    from glyphsense_latin_v796 import LOWERCASE_VARIANTS
    from glyphsense_traditional_v797 import PARTS, COMPONENT_RELATIONS
    from glyphsense_structure_v7910 import STRUCTURE_VARIANTS, CONFUSABLE
    data = {
        'glyphs': [[label, paths(p)] for label, p in v79.GLYPHS.items()],
        'digit_variants': [[label, [paths(p) for p in variants]] for label, variants in DIGIT_VARIANTS.items()],
        'lowercase_variants': [[label, [paths(p) for p in variants]] for label, variants in LOWERCASE_VARIANTS.items()],
        'parts': [[label, paths(p)] for label, p in PARTS.items()],
        'component_relations': [[label, list(rec)] for label, rec in COMPONENT_RELATIONS.items()],
        'structure_variants': [[label, paths(p)] for label, p in STRUCTURE_VARIANTS.items()],
        # frozenset members in sorted order (the pair lookup is symmetric)
        'confusable': [[''.join(sorted(pair)), list(names)] for pair, names in CONFUSABLE.items()],
    }
    text = json.dumps(data, ensure_ascii=False, separators=(',', ':'))
    Path(out).write_text(text + '\n', encoding='utf-8', newline='\n')
    print('ok', out, len(data['glyphs']), 'glyphs')


if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else ROOT / 'app' / 'Dsp.Core' / 'Handwriting' / 'GlyphTemplates.json')
