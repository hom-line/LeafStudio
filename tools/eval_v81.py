# -*- coding: utf-8 -*-
"""Runs `Shell.Tests --eval-v81` by hand against one GGUF model with this repo's llama-server (127.0.0.1 only, processor, the same
arguments as Leaf Studio), in a throwaway profile (never the user's data).

    py -3.12 tools/eval_v81.py --model models/chat/<file>.gguf --evidence <dir> [--runs 3] [--open] [--plain]
"""
import argparse
import json
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'tools'))
import run_suite


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--model', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--runs', type=int, default=1)
    ap.add_argument('--port', type=int, default=18081)
    ap.add_argument('--open', action='store_true', help='not the scorecard: the project is open and its folder may be written')
    ap.add_argument('--plain', action='store_true', help='not the scorecard: tool results with the characters themselves, not \\\\uXXXX')
    a = ap.parse_args()
    ev = Path(a.evidence)
    ev.mkdir(parents=True)   # never over old evidence
    dll = ROOT / 'app/Shell.Tests/bin/Release/net10.0/DuplexScanPDF.Shell.Tests.dll'
    command = [str(ROOT / 'models/runtime/llama-server.exe'), '-m', a.model, '--host', '127.0.0.1', '--port', str(a.port), '-c', '8192']
    (ev / 'server_command.json').write_text(json.dumps(command, ensure_ascii=False, indent=2), encoding='utf-8')
    with open(ev / 'server_log.txt', 'wb') as log:
        server = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT)
        try:
            start = time.time()
            while True:
                if server.poll() is not None or time.time() - start > 600:
                    raise SystemExit('llama-server did not start')
                try:
                    if urllib.request.urlopen('http://127.0.0.1:%d/health' % a.port, timeout=3).status == 200:
                        break
                except OSError:
                    time.sleep(1)
            print('loaded in %.0f s' % (time.time() - start), flush=True)
            for i in range(1, a.runs + 1):
                env = run_suite.throwaway_env(Path(tempfile.mkdtemp(prefix='leaf-eval-')))
                r = subprocess.run(['dotnet', str(dll), '--eval-v81', 'http://127.0.0.1:%d' % a.port, '--evidence', str(ev / ('run%d' % i))] + (['--eval-open'] if a.open else []) + (['--eval-plain'] if a.plain else []),
                                   env=env, cwd=ROOT, capture_output=True, text=True, encoding='utf-8', errors='replace')
                (ev / ('run%d_console.txt' % i)).write_text(r.stdout + r.stderr, encoding='utf-8')
                print('run %d exit %s, %.0f s since start' % (i, r.returncode, time.time() - start), flush=True)
        finally:
            server.kill()
            server.wait()


if __name__ == '__main__':
    main()
