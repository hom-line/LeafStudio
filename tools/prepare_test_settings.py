# -*- coding: utf-8 -*-
"""Prepare the THROW-AWAY settings folder used by run_tests_V0.8.x.bat.

The test BAT points APPDATA at a temporary folder so tests never touch the
tester's real settings.  In an empty folder every GUI test app would show the
modal first-launch notice (grab_set) and block/break the scripts, so the
notice is recorded as accepted here -- in the temporary folder only.
test_first_launch_v076 still uses its own empty folder and tests the popup.
Reads the notice version from Leaf's app/Dsp.Core/AppStore.cs (AppStore.NoticeVersion).
"""
import json
import os
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def notice_version():
    # S5.2b (Q7 A): Leaf has no community_ui.py; the version Leaf checks is AppStore.NoticeVersion
    source = (ROOT / 'app' / 'Dsp.Core' / 'AppStore.cs').read_text(encoding='utf-8')
    found = re.search(r'public const string NoticeVersion = "([^"]+)";', source)
    if not found:
        raise ValueError('AppStore.NoticeVersion not found')
    return found.group(1)


def prepare(appdata):
    folder = Path(appdata) / 'Leaf Studio'   # S6.20 (R5 A): was DuplexScanPDF
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / 'community_preferences.json'
    target.write_text(json.dumps({'accepted_notice_version': notice_version(),
                                  'accepted_notice_utc': 'test-run'}, ensure_ascii=False), encoding='utf-8')
    return target


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    appdata = argv[0] if argv else os.environ.get('APPDATA', '')
    real = os.environ.get('DS_REAL_APPDATA', '')
    if not appdata or (real and Path(appdata).resolve() == Path(real).resolve()):
        print('Refusing: not a temporary test settings folder', file=sys.stderr)
        return 2
    print('Test settings folder prepared:', prepare(appdata))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
