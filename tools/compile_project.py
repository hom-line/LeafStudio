# -*- coding: utf-8 -*-
"""Byte-compile the project's own .py files (used by run_tests_V0.8.x.bat).

`python -m compileall .` also walked into virtual environments and build
folders placed inside the app folder (ocr_env_rev10, .venv, dist, build ...),
whose third-party packages may need a newer Python, and the BAT hid the
message.  This compiles only project files and prints every failure with the
file name and line.  Exit code 1 if any project file fails.
"""
import os
import py_compile
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKIP_DIRS = {'__pycache__', '.git', '.venv', 'venv', 'env', 'dist', 'build', 'site-packages', 'node_modules'}


def project_files(root=ROOT):
    for folder, dirs, files in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS and not d.startswith('ocr_env')
                         and not (Path(folder, d) / 'pyvenv.cfg').is_file())
        for name in sorted(files):
            if name.endswith('.py'):
                yield Path(folder) / name


def main():
    failed = []
    count = 0
    for path in project_files():
        count += 1
        try:
            py_compile.compile(str(path), doraise=True)
        except py_compile.PyCompileError as exc:
            failed.append((path, exc.msg))
        except OSError as exc:  # e.g. read-only folder: cannot write __pycache__
            failed.append((path, 'cannot write compiled file: %s' % exc))
    for path, msg in failed:
        print('COMPILE ERROR:', path.relative_to(ROOT))
        print('   ', str(msg).strip().replace('\n', '\n    '))
    print('Compiled %d project files with Python %s: %d failed' % (count, sys.version.split()[0], len(failed)))
    return 1 if failed else 0


if __name__ == '__main__':
    raise SystemExit(main())
