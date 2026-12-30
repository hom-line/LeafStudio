# -*- coding: utf-8 -*-
"""Publish the S4.7 Leaf folder using only installed dependencies."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from datetime import datetime
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
INVENTORY = ROOT / '_handoff' / 'S4_7_INVENTORY.json'
ENGINE_LOCK = Path('engine/engine.lock.json')
MANIFEST = 'MANIFEST.json'
FORBIDDEN_SUFFIXES = {'.pfx', '.p12', '.key', '.pem'}
FORBIDDEN_NAMES = ('token', 'oauth', 'secret', 'credential', 'evidence', 'models', '_to_delete')
NOTICES = ('THIRD_PARTY_NOTICES_GS04.md', 'notes/THIRD_PARTY_NOTICES_NOTES_UI.md', 'app/THIRD_PARTY_NOTICES_IMAGING.md',
           'app/THIRD_PARTY_LICENSE_LLAMA_CPP.txt', 'app/THIRD_PARTY_NOTICES_STEM.md')
# S6.65 (H1 A): the program that runs Leaf Chat's models (llama.cpp). Only this folder of models\\, never a model.
CHAT_RUNTIME = 'models/runtime'
GLYPHSENSE_ASSETS = (
    'glyphsense_data/author_templates_gs01.json',
    'glyphsense_data/imitated_glyphs_gs04.json',
    'glyphsense_data/lexicon_gs02.txt',
)
# S6.83q (Q2, Q3 A): LeafUpdate.exe swaps the folder for a new version; Leaf copies these out of the folder before it runs.
UPDATER = ('LeafUpdate.exe', 'LeafUpdate.dll', 'LeafUpdate.runtimeconfig.json')
APP_INFO = 'app/Dsp.Core/AppInfo.cs'
README = """# Leaf Studio

在 Windows 雙擊 `Leaf Studio.bat` 啟動。整個資料夾可複製到其他位置。

- {dotnet}
- OCR 需有 Tesseract 和所需語言資料。
- 使用去背時，將模型放到 `models/bg/`，或使用 Leaf 的模型設定。
- Leaf Chat 的模型不在這裡：在「模型管理」按「下載」，或把 `.gguf` 放到 `models/chat/`。執行模型的程式（llama.cpp）在 `models/runtime/`，不要增加或修改裡面的檔案。
- 自動更新（設定 → 自動更新）只換這個資料夾；你自己放進 `models/` 的模型會搬到新版。使用者資料（`%APPDATA%\\Leaf Studio`、`%LOCALAPPDATA%\\Leaf Studio`）不會被動到。
- `MANIFEST.json` 列出資料夾內各交付檔的相對路徑、位元組數和 SHA-256。清單本身沒有自我雜湊。
- `licenses/` 收錄第三方元件說明、建置所用套件的授權資訊及本機套件提供的授權檔。
"""
README_DOTNET = '系統需有 .NET 10 Runtime。'
# V1c (R4 A): the release packages carry their own .NET
README_DOTNET_SELF = '已內含 .NET 10，不用另外安裝。'
# V1c: the helper programs; Leaf copies LeafUpdate.exe alone out of the folder, so in a self-contained package it is one file
HELPERS = ('app/Dsp.BgWorker', 'app/Leaf.Thumbs')          # VW0b (W10 A): the 縮圖幫手 too
UPDATER_PROJECT = 'app/LeafUpdate'


def file_record(path, root):
    with path.open('rb') as file:
        digest = hashlib.file_digest(file, 'sha256').hexdigest()
    return {'path': path.relative_to(root).as_posix(), 'size': path.stat().st_size, 'sha256': digest}


def checked_path(folder, relative):
    name = PurePosixPath(relative.replace('\\', '/'))
    if name.is_absolute() or not name.parts or any(
            ':' in part or part.endswith(('.', ' ')) for part in name.parts):
        raise ValueError(f'Invalid distribution path: {relative}')
    path = folder
    # S6.65 (H1 A): exactly models/runtime (and a file right in it) may carry the name 'models'
    allowed = len(name.parts) <= 3 and name.parts[:2] == ('models', 'runtime') or name.parts == ('models',)
    for i, part in enumerate(name.parts):
        # Every suffix counts, so a backup such as cert.pfx.bak is refused too.
        if any(s.lower() in FORBIDDEN_SUFFIXES for s in PurePosixPath(part).suffixes) or any(
                term in part.lower() for term in FORBIDDEN_NAMES if not (allowed and i == 0 and term == 'models')):
            raise ValueError(f'Forbidden distribution path: {relative}')
        path /= part
        if path.is_symlink() or path.is_junction():
            raise ValueError(f'Distribution path uses a link: {relative}')
    return path


def distribution_files(folder):
    files = []
    for directory, dirs, names in os.walk(folder):
        for name in dirs + names:
            path = Path(directory) / name
            checked_path(folder, path.relative_to(folder).as_posix())
        files.extend(Path(directory) / name for name in names)
    return sorted(files)


def engine_files():
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import engine_lock  # S5.3b (U11 A): was engine_component

    lock = checked_path(ROOT, ENGINE_LOCK.as_posix())
    source = lock.parent / 'bin'
    checked_path(ROOT, 'engine/bin')
    expected = json.loads(lock.read_text(encoding='utf-8-sig'))
    entries = expected['files']
    for item in entries:
        checked_path(source, item['path'])
    distribution_files(source)
    status = engine_lock.check(source / engine_lock.WORKER_EXE, lock_path=lock)
    if not status.ok:
        raise ValueError(f'{status.code}: {status.detail}')
    return source, expected


def runtime_files():
    """S6.65 (H1 A): the files of models\\runtime: exactly the ones RUNTIME.json lists, whose own SHA-256 is pinned in
    ChatRuntime.cs, each with its listed SHA-256."""
    folder = checked_path(ROOT, CHAT_RUNTIME)
    listing = folder / 'RUNTIME.json'
    if not listing.is_file():
        raise ValueError('Chat runtime not found: models/runtime/RUNTIME.json')
    source = (ROOT / 'app/Dsp.UI/HomeChat/ChatRuntime.cs').read_text(encoding='utf-8')
    pinned = re.search(r'RuntimeSha256 = "([0-9a-f]{64})"', source).group(1)
    digest = file_record(listing, folder)['sha256']
    if digest != pinned:
        raise ValueError(f'Chat runtime list is not the pinned one: {digest}')
    expected = {'RUNTIME.json': digest, **json.loads(listing.read_text(encoding='utf-8'))['files']}
    actual = {p.name for p in folder.iterdir()}
    if actual != set(expected):
        raise ValueError(f'Chat runtime files differ from RUNTIME.json: {sorted(actual ^ set(expected))}')
    for name, sha256 in expected.items():
        if file_record(checked_path(ROOT, f'{CHAT_RUNTIME}/{name}'), folder)['sha256'] != sha256.lower():
            raise ValueError(f'Chat runtime file changed: {name}')
    return expected


def product_version():
    """S6.83q: the version in AppInfo.ProductVersion (V1.0.0)."""
    found = re.search(r'ProductVersion = "(V\d+\.\d+\.\d+)"', (ROOT / APP_INFO).read_text(encoding='utf-8'))
    if not found:
        raise ValueError('AppInfo.ProductVersion not found')
    return found.group(1)


def write_update_files(stage, kind='portable'):
    """S6.83q (Q2 A): version.json (LeafUpdate compares it with the version list) and install-kind.json ("portable"; the
    installer writes "setup"); LeafUpdate.exe must be there (V1c: alone, as one file, when the package carries .NET)."""
    self_contained = (stage / 'hostfxr.dll').is_file()
    # V1c: Leaf Studio.exe itself uses LeafUpdate.dll (the --update-check answer), so it stays; with .NET inside, LeafUpdate.exe
    # is one file and its runtimeconfig is gone, so the copy Leaf runs never looks for a .NET on the computer
    for name in (UPDATER[:2] if self_contained else UPDATER):
        if not (stage / name).is_file():
            raise ValueError(f'LeafUpdate is missing from the publish output: {name}')
    if self_contained and any((stage / name).exists() for name in (UPDATER[2], 'LeafUpdate.deps.json')):
        raise ValueError('LeafUpdate.exe must be one file in a self-contained package')
    (stage / 'version.json').write_text(json.dumps({'version': product_version()}) + '\n', encoding='utf-8', newline='\n')
    (stage / 'install-kind.json').write_text(json.dumps({'kind': kind}) + '\n', encoding='utf-8', newline='\n')


def copy_file(source, stage, relative):
    destination = checked_path(stage, relative)
    source = Path(source)
    if source.is_symlink() or source.is_junction():
        raise ValueError(f'Distribution source is a link: {source}')
    if destination.exists():
        raise ValueError(f'Duplicate distribution path: {relative}')
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, destination)


def copy_notices(stage):
    for notice in NOTICES:
        copy_file(ROOT / notice, stage, 'licenses/' + Path(notice).name)
    # Use the assets resolved by the offline build to locate license declarations and bundled texts.
    assets = json.loads((ROOT / 'app/Shell.Desktop/obj/project.assets.json').read_text(encoding='utf-8'))
    deps = json.loads((stage / 'Leaf Studio.deps.json').read_text(encoding='utf-8'))
    for identity, library in deps['libraries'].items():
        if library['type'] != 'package':
            continue
        package = assets['libraries'][identity]
        cached = next((Path(folder) / package['path'] for folder in assets['packageFolders']
                       if (Path(folder) / package['path']).is_dir()), None)
        if cached is None:
            raise ValueError(f'Offline package not found: {identity}')
        for relative in package['files']:
            basename = Path(relative).name.lower()
            if basename.endswith('.nuspec') or basename.startswith(('license', 'licence', 'notice', 'thirdpartynotice')):
                copy_file(cached / relative, stage, f"licenses/{package['path']}/{relative}")


def prune_publish(stage):
    """D275 A: Windows x64 only (other platforms are stage 5); no debug symbols. Only the fresh staging folder is
    touched."""
    runtimes = stage / 'runtimes'
    if runtimes.is_dir():
        for rid in runtimes.iterdir():
            if rid.name != 'win-x64' and rid.is_dir() and not rid.is_symlink():
                shutil.rmtree(rid)
    for pdb in stage.rglob('*.pdb'):
        pdb.unlink()


def dotnet(args):
    subprocess.run(['dotnet', *args], cwd=ROOT, env=dict(os.environ, AVALONIA_TELEMETRY_OPTOUT='1',
                                                        DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1'), check=True)


def check_self_contained(stage):
    """V1c (R4 A): every program in the package carries .NET (no "framework" to find on the person's computer)."""
    for config in stage.glob('*.runtimeconfig.json'):
        options = json.loads(config.read_text(encoding='utf-8'))['runtimeOptions']
        if 'includedFrameworks' not in options or 'framework' in options or 'frameworks' in options:
            raise ValueError(f'Not self-contained: {config.name}')
    if not (stage / 'hostfxr.dll').is_file() or not (stage / 'coreclr.dll').is_file():
        raise ValueError('The .NET runtime is not in the package')


def make_dist(out='dist/Leaf Studio', self_contained=False):
    source, lock = engine_files()
    runtime = runtime_files()
    sources = [*GLYPHSENSE_ASSETS]
    for relative in sources:
        if not checked_path(ROOT, relative).is_file():
            raise ValueError(f'Distribution asset not found: {relative}')
    build = checked_path(ROOT, 'build')
    build.mkdir(exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix='leaf-publish-', dir=build))
    print(f'Publish staging: {stage}', flush=True)
    if not self_contained:
        dotnet(['publish', str(ROOT / 'app/Shell.Desktop'), '--configuration', 'Release',
                '--self-contained', 'false', '--no-restore', '--output', str(stage)])
    else:
        # V1c (R4 A): win-x64 with .NET inside. The helper exes come in twice through Dsp.UI's references (with and without
        # the runtime id), so they are published again on top, self-contained, and LeafUpdate as one file.
        rid = ['--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'true']
        dotnet(['publish', str(ROOT / 'app/Shell.Desktop'), *rid, '-p:ErrorOnDuplicatePublishOutputFiles=false', '--output', str(stage)])
        for helper in HELPERS:
            dotnet(['publish', str(ROOT / helper), *rid, '--output', str(stage)])
        single = Path(tempfile.mkdtemp(prefix='leaf-update-', dir=build))
        try:
            dotnet(['publish', str(ROOT / UPDATER_PROJECT), *rid, '-p:PublishSingleFile=true',
                    '-p:IncludeNativeLibrariesForSelfExtract=true', '--output', str(single)])
            for name in (UPDATER[0], UPDATER[2], 'LeafUpdate.deps.json'):
                if (stage / name).exists():
                    (stage / name).unlink()
            shutil.copyfile(single / UPDATER[0], stage / UPDATER[0])
        finally:
            shutil.rmtree(single, ignore_errors=True)
        check_self_contained(stage)
    prune_publish(stage)
    distribution_files(stage)

    for entry in lock['files']:
        relative = entry['path'].replace('\\', '/')
        destination = f'engine/bin/{relative}'
        copy_file(checked_path(source, relative), stage, destination)
        copied = file_record(stage / destination, stage)
        if (copied['size'], copied['sha256']) != (entry['size'], entry['sha256'].lower()):
            raise ValueError(f'Engine file changed during packaging: {relative}')
    # The installation provenance is a machine-local path. Runtime verification uses the pinned hashes.
    lock.pop('installedFrom', None)
    (stage / ENGINE_LOCK).write_text(json.dumps(lock, indent=2) + '\n', encoding='utf-8', newline='\n')

    for relative in sources:
        copy_file(ROOT / relative, stage, relative)
    for name, sha256 in runtime.items():
        copy_file(ROOT / CHAT_RUNTIME / name, stage, f'{CHAT_RUNTIME}/{name}')
        if file_record(stage / CHAT_RUNTIME / name, stage)['sha256'] != sha256.lower():
            raise ValueError(f'Chat runtime file changed during packaging: {name}')
    # codex665 #19: nothing else came into that folder (the program refuses to start with one file more)
    extra = {p.name for p in (stage / CHAT_RUNTIME).iterdir()} ^ set(runtime)
    if extra:
        raise ValueError(f'Chat runtime files in the distribution differ from RUNTIME.json: {sorted(extra)}')
    if any(path.suffix.lower() in ('.py', '.pyc') for path in distribution_files(stage)):
        raise ValueError('Python source or bytecode in distribution')
    copy_notices(stage)
    # S6.20 (R3 A): Leaf Studio.exe, started by Leaf Studio.bat
    (stage / 'Leaf Studio.bat').write_bytes(
        b'@echo off\r\nsetlocal\r\ncd /d "%~dp0"\r\n"%~dp0Leaf Studio.exe" %*\r\nexit /b %errorlevel%\r\n')
    (stage / 'README_zh_TW.md').write_text(README.format(dotnet=README_DOTNET_SELF if self_contained else README_DOTNET),
                                           encoding='utf-8', newline='\n')
    write_update_files(stage)
    manifest = [file_record(path, stage) for path in distribution_files(stage)]
    (stage / MANIFEST).write_text(json.dumps({'files': manifest}, indent=2) + '\n',
                                  encoding='utf-8', newline='\n')

    # A relative output is checked inside the repository; an absolute one is a test's own work folder (T196).
    final = Path(out) if Path(out).is_absolute() else checked_path(ROOT, out)
    if final.exists() and (final.is_symlink() or final.is_junction()):
        raise ValueError(f'Output path is a link: {final}')
    final.parent.mkdir(exist_ok=True)
    old = None
    if final.exists():
        old = final.with_name('Leaf.old-' + datetime.now().strftime('%Y%m%d_%H%M%S_%f'))
        final.rename(old)
    try:
        stage.rename(final)
    except OSError:
        if old is not None and not final.exists():
            old.rename(final)
        raise
    print(f'{final}: {len(manifest) + 1} files, '
          f'{sum(entry["size"] for entry in manifest) + (final / MANIFEST).stat().st_size} bytes')


if __name__ == '__main__':
    try:
        args = [a for a in sys.argv[1:] if a != '--self-contained']
        make_dist(args[0] if args else 'dist/Leaf Studio', self_contained='--self-contained' in sys.argv[1:])
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as exc:
        sys.exit(f'Leaf packaging stopped: {exc}')
