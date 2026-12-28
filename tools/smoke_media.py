# -*- coding: utf-8 -*-
"""S6.81 (M1 A): the 工作台's player (WebView2) in a real window, scenario media-selftest.

    python tools/smoke_media.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 60]

The program makes a 3-second WAV in a temporary folder of its own and plays it (muted): its length is known, it plays on, a jump to
2 s lands there. Then the page asks for another address and for a counting server on 127.0.0.1 (this computer only) of this script's,
and tries to go there: all must be refused and the server must get nothing. The longest UI-thread gap is < 1.5 s. Nothing of the
user's is read or written; no internet is used. Without the WebView2 runtime: NOT_RUN. Prints one line starting with
"MEDIA SELFTEST". Exit 0 pass, 1 fail, 3 not run. The window is driven automatically: AUTOMATED_PASS_ONLY at most.
"""
import argparse
import http.server
import json
import shutil
import subprocess
import sys
import tempfile
import threading
from pathlib import Path


class Counter(http.server.BaseHTTPRequestHandler):
    hits = []

    def _any(self):
        Counter.hits.append(self.path)
        self.send_response(200)
        self.send_header('Content-Type', 'text/plain')
        self.send_header('Access-Control-Allow-Origin', '*')
        self.end_headers()
        self.wfile.write(b'reached')

    do_GET = do_POST = do_HEAD = do_OPTIONS = _any

    def log_message(self, *args):
        pass


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument('--exe', required=True)
    ap.add_argument('--evidence', required=True)
    ap.add_argument('--seconds', type=float, default=60)
    a = ap.parse_args(argv)
    ev = Path(a.evidence)
    ev.mkdir(parents=True, exist_ok=True)
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Counter)
    port = server.server_address[1]
    threading.Thread(target=server.serve_forever, daemon=True).start()
    work = Path(tempfile.mkdtemp(prefix='leaf_media_selftest_'))
    try:
        result = work / 'media.json'
        proc = subprocess.run([a.exe, '--media-selftest', str(result), str(work / 'work'), str(port)],
                              capture_output=True, timeout=a.seconds + 120)
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    finally:
        server.shutdown()
        shutil.rmtree(work, ignore_errors=True)
    r['server_hits'] = list(Counter.hits)
    r['exit'] = proc.returncode
    (ev / 'media_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    if r.get('error') == 'no WebView2 runtime':
        print('MEDIA SELFTEST: NOT_RUN (no WebView2 runtime)')
        return 3
    ok = bool(r.get('ok')) and r.get('exit') == 0 and not Counter.hits
    print('MEDIA SELFTEST: %s, WebView2 %s, length %s, playing %s, after the jump %s, file given %s times (%s in parts), %s requests and %s navigations refused, server hits %d, longest UI gap %s s%s' % (
        'PASS' if ok else 'FAIL', r.get('runtime', '?'), r.get('loaded'), r.get('playing'), r.get('jumped'), r.get('served'), r.get('parts'),
        r.get('blocked'), r.get('refused'), len(Counter.hits), r.get('max_ui_gap_s'), '' if ok else ' (' + (r.get('error') or r.get('asked') or '') + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
