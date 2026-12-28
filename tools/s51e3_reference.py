"""S5.1e3: answer handwriting-font requests from this worktree's Python code.

Usage: s51e3_reference.py input.json output.json.  The caller supplies a fresh
APPDATA/LOCALAPPDATA/TEMP/TMP, as RunE2Tool does for every invocation.
"""
import json
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / 'algo'))
from algo.handwriting_ops import font
from algo_ops import OpError


def main():
    source, target = map(Path, sys.argv[1:3])
    if len(sys.argv) > 3:
        import glyphsense_authorbank_gs01
        glyphsense_authorbank_gs01.IMITATED_PATH = Path(sys.argv[3])
    requests = json.loads(source.read_text(encoding='utf-8'))
    answers = []
    for req in requests:
        start = time.perf_counter()
        try:
            answer = font(target.parent, req)
        except OpError as error:
            answer = {'error': error.code}
        answer['seconds'] = time.perf_counter() - start
        answers.append(answer)
    target.write_text(json.dumps(answers, ensure_ascii=False), encoding='utf-8')


if __name__ == '__main__':
    main()
