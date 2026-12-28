# -*- coding: utf-8 -*-
"""S6.49 (spec 5, W1-W2 A; "Canvas: 先運行測試"): the real Canvas preview (WebView2) in a real window, scenario canvas-selftest.

    python tools/smoke_canvas.py --exe "<Leaf Studio.exe>" --evidence <dir> [--seconds 60]

A counting server listens on 127.0.0.1 (this computer only); the test page tries to reach it with fetch, an <img>, window.open and a
link click (the other addresses it uses end in .invalid, which never resolves). Pass: the page's script ran, every one of those was
refused (by the CSP and, in a page without it, by the web view itself), the server got no request at all, a page whose script never
lets go was stopped after about 10 s (W2 A) and the next page ran, the longest UI-thread gap is < 1.5 s. The program gets its own temporary data folder (nothing of the user's is read or written). No internet is used.
Without the WebView2 runtime: NOT_RUN. Prints one line starting with "CANVAS SELFTEST". Exit 0 pass, 1 fail, 3 not run.
The window is driven automatically: AUTOMATED_PASS_ONLY at most.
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
    work = Path(tempfile.mkdtemp(prefix='LeafStudio-test-chat-canvas-'))
    try:
        result = work / 'canvas.json'
        proc = subprocess.run([a.exe, '--canvas-selftest', str(result), str(work / 'data'), str(port)],
                              capture_output=True, timeout=a.seconds + 120)
        r = json.loads(result.read_text(encoding='utf-8')) if result.is_file() else {'ok': False, 'error': 'no result (exit %s)' % proc.returncode}
    finally:
        server.shutdown()
        shutil.rmtree(work, ignore_errors=True)
    r['server_hits'] = list(Counter.hits)
    r['exit'] = proc.returncode
    (ev / 'canvas_selftest.json').write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding='utf-8')
    if r.get('error') == 'no WebView2 runtime':
        print('CANVAS SELFTEST: NOT_RUN (no WebView2 runtime)')
        return 3
    ok = bool(r.get('ok')) and r.get('exit') == 0 and not Counter.hits
    print('CANVAS SELFTEST: %s, WebView2 %s, refused %s navigations, %s requests blocked, server hits %d, busy page stopped after %s s, longest UI gap %s s%s' % (
        'PASS' if ok else 'FAIL', r.get('runtime', '?'), r.get('refused'), r.get('blocked'), len(Counter.hits), r.get('hung_after_s'), r.get('max_ui_gap_s'),
        '' if ok else ' (' + (r.get('error') or json.dumps({k: r.get(k) for k in ('phase1', 'phase2')}, ensure_ascii=False)) + ')'))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
