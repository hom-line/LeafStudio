"""Freeze S5.3a Python answers under isolated tmp profiles.

Run twice, compare byte-for-byte after normalising the fields that the C# tests
already ignore (line tokens and timestamps), then copy into tests/reference/s53a.
After algorithm retirement, make a temporary copy of this worktree, restore the
relative paths from _to_delete/S5.3a into that copy, and run this tool there.
Never run it with the real APPDATA, LOCALAPPDATA, or USERPROFILE.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
DEST = ROOT / 'tests' / 'reference' / 's53a'
GROUPS = ('t188', 't200', 't206', 't207', 't209', 't210', 't211', 't212', 't213', 't214', 't215', 't216', 't217', 't218')


def isolated_env(base: Path) -> dict[str, str]:
    env = os.environ.copy()
    for key, name in (('APPDATA', 'appdata'), ('LOCALAPPDATA', 'localappdata'),
                      ('USERPROFILE', 'userprofile'), ('TEMP', 'temp'), ('TMP', 'temp')):
        folder = base / name
        folder.mkdir(parents=True, exist_ok=True)
        env[key] = str(folder)
    env['PYTHONDONTWRITEBYTECODE'] = '1'
    env['PYTHONHASHSEED'] = '0'
    env['OPENBLAS_NUM_THREADS'] = '1'
    extra = os.environ.get('S53A_PYTHON_SITE') or r'C:\Users\USER\AppData\Roaming\Python\Python312\site-packages'
    env['PYTHONPATH'] = os.pathsep.join((str(ROOT), str(ROOT / 'algo'), extra))
    return env


def invoke(script: str, args: list[str], env: dict[str, str]) -> str:
    command = [sys.executable, '-B', str(ROOT / 'tools' / script), *args]
    completed = subprocess.run(command, cwd=ROOT, env=env,
                               stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=3600)
    if completed.returncode:
        error = completed.stderr[-2500:].decode('utf-8', errors='replace')
        raise RuntimeError(f'{script} {args}: exit {completed.returncode}: {error}')
    return completed.stdout.decode('utf-8', errors='replace')


def write_json(path: Path, value: object) -> None:
    path.write_text(json.dumps(value, ensure_ascii=False, separators=(',', ':')) + '\n',
                    encoding='utf-8', newline='\n')


def normalize_tokens(value: object) -> object:
    if isinstance(value, dict):
        return {k: ('<TOKEN>' if k == 'lineToken' and v is not None else normalize_tokens(v))
                for k, v in value.items()}
    if isinstance(value, list):
        return [normalize_tokens(v) for v in value]
    return value


def worker_answer(group: str, output: Path) -> None:
    sys.path[:0] = [str(ROOT), str(ROOT / 'algo')]
    if group == 't188':
        from PIL import Image
        from algo_ops import OpError
        from bg_ops import remove
        source = output / 'source.png'
        Image.new('RGB', (10, 1), (134, 52, 90)).save(source)
        os.environ['DSPDF_BG_MODEL_FILE'] = str(output / 'missing-model.onnx')
        cases = (('../source.png', 'mask.png', 10), ('source.png', '../mask.png', 10),
                 ('source.png', 'mask.png', 8001))
        answers = []
        for image, mask, width in cases:
            if width == 8001:
                Image.new('RGB', (8001, 1), (134, 52, 90)).save(source)
            try:
                remove(str(output), {'Image': image, 'Output': mask}, None)
                raise AssertionError('expected a refusal')
            except OpError as error:
                answers.append(error.code)
        write_json(output / 'answers.json', answers)
        return
    import handwriting_ops as hw
    from tools.s51e1_reference import inspect
    ink = [[[0.2, 0.2], [0.8, 0.8]]]
    if group == 't210':
        hw.remember(output, {'Kind': 'glyph', 'Text': 'Z', 'Strokes': ink})
        result = hw.recognize(output, {'Strokes': ink, 'Canvas': [760, 245], 'Mode': 'single',
                                       'Scope': 'letters', 'Memory': True, 'V799': False,
                                       'V7910': False, 'Gs01': False, 'Imitated': True,
                                       'Steady': True, 'Guides': True})
        write_json(output / 'answer.json', normalize_tokens(result))
    else:
        hw.remember(output, {'Kind': 'phrase', 'Text': '你好', 'LineToken': 'unknown-line-token',
                             'Strokes': ink, 'Canvas': [760, 245]})
        result = inspect(Path(os.environ['APPDATA']).parent)
        for db in ('glyphsense_v79.sqlite3', 'glyphsense_phrases_v797.sqlite3'):
            details = result.get(db)
            if details:
                details['rows'] = [list(row[:-1]) + ['<TIME>'] for row in details['rows']]
        write_json(output / 'inspect.json', result)


def t207_cases():
    from PIL import Image
    for gradient in (False, True):
        width, height, cx, cy, radius = 640, 480, 320, 240, 148
        pixels = bytearray(width * height * 4)
        for y in range(height):
            for x in range(width):
                nx, ny = (x + .5 - cx) / radius, (y + .5 - cy) / radius
                r2 = nx * nx + ny * ny
                at = (y * width + x) * 4
                if r2 <= 1:
                    light = .4 + .6 * max(0, .87 * (1 - r2) ** .5 - .32 * nx - .37 * ny)
                    pixels[at:at + 3] = bytes((int(245 * light), int(131 * light), int(29 * light)))
                else:
                    bg = 84 + 96 * x // width + 30 * y // height if gradient else 158
                    pixels[at:at + 3] = bytes((bg, bg + 15, bg + 34))
                pixels[at + 3] = 255
        yield ('i25-gradient' if gradient else 'i25-solid', width, height, bytes(pixels))
    photo = ROOT / 'app' / 'Imaging.Tests' / 'RealPhotos' / 'sequences' / 'page-turn-065.jpg'
    with Image.open(photo) as image:
        rgba = image.convert('RGBA')
        yield 'i28-photo', rgba.width, rgba.height, rgba.tobytes()
    for name, width, height, fill in (
        ('tiny', 7, 5, 0), ('wide', 8000, 40, 0), ('tall-limit', 40, 8000, 0),
        ('white', 137, 113, 255), ('black', 137, 113, 1), ('transparent', 13, 17, 2)):
        pixels = bytearray(width * height * 4)
        for y in range(height):
            for x in range(width):
                at = (y * width + x) * 4
                pixels[at] = (x * 17 + y * 31) % 256 if fill in (0, 2) else 0 if fill == 1 else 255
                pixels[at + 1] = (x * 7 + y * 53 + 41) % 256 if fill in (0, 2) else 0 if fill == 1 else 255
                pixels[at + 2] = (x * 29 + y * 3 + 87) % 256 if fill in (0, 2) else 0 if fill == 1 else 255
                pixels[at + 3] = (x * 43 + y * 11) % 256 if fill == 2 else 255
        yield name, width, height, bytes(pixels)


def group_once(group: str, folder: Path, env: dict[str, str]) -> None:
    if group != 't216':  # Pillow probe owns creation and requires an absent output directory.
        folder.mkdir(parents=True, exist_ok=False)
    if group == 't188':
        invoke('s53a_freeze.py', ['--worker-answer', group, str(folder)], env)
    elif group == 't200':
        from PIL import Image
        samples = ROOT / 'app' / 'Shell.Tests' / 'Samples' / 's51b'
        answer = {}
        for name in ('english', 'mixed', 'table', 'rgb_dpi', 'rgba', 'gray', 'gray_alpha', 'palette', 'bilevel', 'gray16'):
            with Image.open(samples / (name + '.png')) as image:
                answer[name] = {'mode': image.mode, 'size': list(image.size),
                                'pixel_sha256': hashlib.sha256(image.tobytes()).hexdigest()}
        write_json(folder / 'pillow.json', answer)
    elif group == 't206':
        invoke('s51d_reference.py', [str(folder)], env)
    elif group == 't207':
        for name, width, height, rgba in t207_cases():
            (folder / (name + '.rgba')).write_bytes(rgba)
            invoke('s51d_reference.py', ['--infer-case', str(folder), name, str(width), str(height)], env)
        write_json(folder / 'cases.json', [[name, width, height] for name, width, height, _ in t207_cases()])
    elif group == 't209':
        invoke('s51e1_reference.py', [str(folder)], env)
        data = json.loads((folder / 'reference.json').read_text(encoding='utf-8'))
        for step in data:
            for db in ('glyphsense_v79.sqlite3', 'glyphsense_phrases_v797.sqlite3'):
                details = step['files'].get(db)
                if details:
                    for row in details['rows']:
                        row[-1] = '<TIME>'
        write_json(folder / 'reference.json', data)
        for name in ('capture.json', 'capture-unconfirmed.json'):
            path = folder / 'work' / name
            value = path.read_bytes()
            value = re.sub(rb'"captured_at_utc": "[^"]+"',
                           b'"captured_at_utc": "2020-01-01T00:00:00.000000+00:00"', value)
            path.write_bytes(value)
        # Only the files read by the C# test are frozen; Python's live SQLite state is not an answer file.
        for name in ('actions.json', 'reference.json'):
            shutil.copyfile(folder / name, folder / ('frozen-' + name))
        for name in ('capture.json', 'capture-unconfirmed.json'):
            shutil.copyfile(folder / 'work' / name, folder / ('frozen-' + name))
    elif group in ('t210', 't211'):
        invoke('s53a_freeze.py', ['--worker-answer', group, str(folder)], env)
    elif group == 't212':
        invoke('s51e2_reference.py', ['--math-vectors', str(folder / 'e2_math.tsv')], env)
    elif group == 't213':
        invoke('s51e2_reference.py', ['--random-vectors', str(folder / 'e2_random.tsv')], env)
    elif group == 't214':
        invoke('s51e2_reference.py', ['--shortlist-vectors', str(folder)], env)
    elif group == 't215':
        stdout = invoke('s51e2_i18n_extract.py', ['--reference', str(folder / 'e2_i18n.tsv')], env)
        write_json(folder / 'status.json', json.loads(stdout))
    elif group == 't216':
        invoke('s51e2_pillow_probe.py', [str(folder)], env)
    elif group == 't217':
        for name, args in (('reference', []), ('stable', ['--stable'])):
            sub = folder / name
            subenv = isolated_env(folder.parent / ('profile-' + group + '-' + name))
            invoke('s51e2_reference.py', [*args, str(sub)], subenv)
            ref = sub / 'reference.json'
            write_json(ref, normalize_tokens(json.loads(ref.read_text(encoding='utf-8'))))
    elif group == 't218':
        original = os.environ.get('S53A_T218_INPUT')
        if original:
            source = Path(original)
        elif (DEST / 't218' / 'input.json').is_file():
            source = DEST / 't218'
        else:
            candidates = sorted((ROOT / 'tmp').glob('e2run-handfont-*/input.json'),
                                key=lambda p: p.stat().st_mtime, reverse=True)
            if not candidates:
                raise RuntimeError('T218 input not found; run the unmodified T218 test first')
            source = candidates[0].parent
        for name in ('input.json', 'imitated_glyphs_gs04.json'):
            shutil.copyfile(source / name, folder / name)
        invoke('s51e3_reference.py', [str(folder / 'input.json'), str(folder / 'answer.json'),
                                      str(folder / 'imitated_glyphs_gs04.json')], env)
        answer = json.loads((folder / 'answer.json').read_text(encoding='utf-8'))
        for item in answer:
            item['seconds'] = 0.0  # measurement only; the C# test does not compare this field
        write_json(folder / 'answer.json', answer)
    else:
        raise ValueError(group)


def selected_files(group: str, folder: Path) -> dict[str, Path]:
    if group == 't188':
        return {'answers.json': folder / 'answers.json'}
    if group == 't209':
        names = ('frozen-actions.json', 'frozen-reference.json', 'frozen-capture.json',
                 'frozen-capture-unconfirmed.json')
        return {name.removeprefix('frozen-'): folder / name for name in names}
    if group == 't217':
        names = ('reference/cases.json', 'reference/extra-ink.json', 'reference/reference.json',
                 'stable/reference.json', 'stable/tie-steps.json')
        return {name: folder / name for name in names}
    if group == 't214':
        names = ('metadata.json', 'matrix-single.f32', 'matrix-line.f32', 'vectors.f32', 'similarities.f32')
        return {name: folder / name for name in names}
    if group == 't206':
        return {p.name: p for p in folder.iterdir() if p.is_file()}
    if group == 't207':
        return {p.name: p for p in folder.iterdir() if p.is_file()}
    if group == 't216':
        return {p.name: p for p in folder.iterdir() if p.is_file()}
    return {p.name: p for p in folder.iterdir() if p.is_file()}


def add_manifest() -> None:
    manifest_path = ROOT / 'tests' / 'reference' / 'MANIFEST.json'
    original = manifest_path.read_text(encoding='utf-8')
    manifest = json.loads(original)
    if json.dumps(manifest, ensure_ascii=False, indent=1) + '\n' != original:
        raise RuntimeError('MANIFEST.json formatting changed; refusing to rewrite existing entries')
    if 's53a' in manifest['references']:
        raise RuntimeError('s53a already recorded; refusing to replace existing hashes')
    files = {}
    for path in sorted(DEST.rglob('*')):
        if path.is_file():
            files[path.relative_to(DEST).as_posix()] = {
                'size': path.stat().st_size, 'sha256': hashlib.sha256(path.read_bytes()).hexdigest(),
                'placeholders': False,
            }
    if not files:
        raise RuntimeError('no s53a answers to record')
    manifest['references']['s53a'] = {'files': files}
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=1) + '\n',
                             encoding='utf-8', newline='\n')
    print('MANIFEST.json s53a', len(files), 'new hashes', flush=True)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument('--group', action='append', choices=GROUPS)
    parser.add_argument('--worker-answer', nargs=2, metavar=('GROUP', 'OUTPUT'))
    parser.add_argument('--manifest-only', action='store_true')
    args = parser.parse_args()
    if args.manifest_only:
        add_manifest()
        return
    if args.worker_answer:
        group, target = args.worker_answer
        worker_answer(group, Path(target))
        return
    root = ROOT / 'tmp' / ('s53a-freeze-' + uuid.uuid4().hex[:12])
    root.mkdir(parents=True, exist_ok=False)
    for group in args.group or GROUPS:
        first, second = (root / f'pass{n}' / group for n in (1, 2))
        group_once(group, first, isolated_env(root / 'profile1' / group))
        group_once(group, second, isolated_env(root / 'profile2' / group))
        one, two = selected_files(group, first), selected_files(group, second)
        if one.keys() != two.keys():
            raise RuntimeError(f'{group}: output file sets differ')
        for name in one:
            if hashlib.sha256(one[name].read_bytes()).digest() != hashlib.sha256(two[name].read_bytes()).digest():
                raise RuntimeError(f'{group}: two runs differ at {name}')
        destination = DEST / group
        if destination.exists():
            raise RuntimeError(f'{destination} already exists; refusing to replace answers')
        for name, source in one.items():
            target = destination / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
        print(group, len(one), 'files, two runs identical', flush=True)


if __name__ == '__main__':
    main()
