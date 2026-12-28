// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Engine.Python;

/// <summary>The program that <see cref="PersistentPythonKernelService"/> runs in Python.</summary>
internal static class PythonKernelWorkerScript
{
    public const string Text = """
import ast
import base64
import io
import json
import os
import sys
import time
import traceback
import types

FRAME_PREFIX = "__LEAF_KERNEL_JSON__:"
REAL_STDOUT = sys.__stdout__
PLOTS_DIR = os.environ.get("LEAF_PLOTS_DIR", "")
MAX_ROWS = 100
MAX_COLS = 30
MAX_VARS = 500          # S6.76 (P3 A)
MAX_RESULT = 10000

user_ns = {"__name__": "__main__", "__doc__": None, "__package__": None}
exec_count = 0
current_req_id = ""
current_cell_id = ""
plot_seq = 0
_mpl_hooked = False

def emit(obj):
    line = FRAME_PREFIX + json.dumps(obj, ensure_ascii=False) + "\n"
    REAL_STDOUT.write(line)
    REAL_STDOUT.flush()

class StreamForwarder(io.TextIOBase):
    def __init__(self, stream_name):
        self.stream_name = stream_name
    def write(self, s):
        if s:
            emit({"type": "stream", "id": current_req_id, "stream": self.stream_name, "text": str(s)})
        return len(s) if s else 0
    def flush(self):
        pass

def capture_matplotlib_figures():
    global plot_seq
    plt = sys.modules.get("matplotlib.pyplot")
    if plt is None:
        return
    try:
        fig_nums = list(plt.get_fignums())
        if not fig_nums:
            return
        if PLOTS_DIR:
            os.makedirs(PLOTS_DIR, exist_ok=True)
        for num in fig_nums:
            fig = plt.figure(num)
            plot_seq += 1
            buf = io.BytesIO()
            fig.savefig(buf, format="png", dpi=150, bbox_inches="tight")
            raw = buf.getvalue()
            buf.close()
            file_path = ""
            if PLOTS_DIR:
                ts = time.strftime("%H%M%S")
                file_path = os.path.join(PLOTS_DIR, f"plot_{ts}_{plot_seq:03d}.png")
                with open(file_path, "wb") as f:
                    f.write(raw)
            b64 = base64.b64encode(raw).decode("ascii")
            emit({
                "type": "plot",
                "id": current_req_id,
                "cellId": current_cell_id,
                "filePath": file_path,
                "pngBase64": b64
            })
        plt.close("all")
    except Exception:
        pass

def _leaf_show(*args, **kwargs):
    capture_matplotlib_figures()

def ensure_matplotlib_hook():
    global _mpl_hooked
    plt = sys.modules.get("matplotlib.pyplot")
    if plt is None or getattr(plt, "show", None) is _leaf_show:
        return
    # S6.79b: not while pyplot is still being read: its own show() would come after ours (and warn "non-interactive")
    if getattr(getattr(plt, "__spec__", None), "_initializing", False) or not hasattr(plt, "show"):
        return
    try:
        plt.show = _leaf_show
        _mpl_hooked = True
    except Exception:
        pass

_orig_import = __import__
def _hooked_import(name, globals=None, locals=None, fromlist=(), level=0):
    mod = _orig_import(name, globals, locals, fromlist, level)
    if name == "matplotlib" or name.startswith("matplotlib."):
        ensure_matplotlib_hook()
    return mod

import builtins
builtins.__import__ = _hooked_import

def _person_traceback(exc):
    # S6.79b: the error without the worker's own lines (its import hook, its exec), also in chained errors
    te = traceback.TracebackException(type(exc), exc, exc.__traceback__)
    seen = set()
    todo = [te]
    while todo:
        t = todo.pop()
        if t is None or id(t) in seen:
            continue
        seen.add(id(t))
        t.stack = traceback.StackSummary.from_list([f for f in t.stack if f.filename != __file__])
        todo.append(t.__cause__)
        todo.append(t.__context__)
    return te

def safe_str(val, limit=200):
    try:
        s = repr(val)
    except Exception:
        s = f"<{type(val).__name__}>"
    return s if len(s) <= limit else s[:limit - 3] + "..."

def inspect_namespace():
    out = []
    for k, v in list(user_ns.items()):
        if k.startswith("_"):
            continue
        if isinstance(v, (types.ModuleType, types.FunctionType, types.BuiltinFunctionType, type)):
            continue
        if len(out) >= MAX_VARS:
            break
        tname = type(v).__name__
        mod = getattr(type(v), "__module__", "")
        entry = {
            "name": k,
            "type": tname,
            "category": "Object",
            "shape": "-",
            "dtype": tname,
            "summary": safe_str(v),
            "table": None
        }
        try:
            if mod.startswith("pandas") and tname == "DataFrame":
                nrows, ncols = v.shape
                entry["category"] = "DataFrame"
                entry["shape"] = f"({nrows}, {ncols})"
                entry["dtype"] = "DataFrame"
                sub = v.iloc[:MAX_ROWS, :MAX_COLS]
                cols = ["index"] + [str(c) for c in sub.columns.tolist()]
                rows = []
                for idx_val, row_vals in zip(sub.index.tolist(), sub.values.tolist()):
                    rows.append([str(idx_val)] + [safe_str(x, 60) for x in row_vals])
                entry["table"] = {
                    "columns": cols,
                    "rows": rows,
                    "totalRows": int(nrows),
                    "totalCols": int(ncols),
                    "truncated": nrows > MAX_ROWS or ncols > MAX_COLS
                }
            elif mod.startswith("numpy") and tname == "ndarray":
                entry["category"] = "Array"
                entry["shape"] = str(v.shape)
                entry["dtype"] = str(v.dtype)
                if v.ndim == 1:
                    n = int(v.shape[0])
                    sub = v[:MAX_ROWS].tolist()
                    entry["table"] = {
                        "columns": ["index", "value"],
                        "rows": [[str(i), safe_str(x, 60)] for i, x in enumerate(sub)],
                        "totalRows": n,
                        "totalCols": 1,
                        "truncated": n > MAX_ROWS
                    }
                elif v.ndim == 2:
                    nr, nc = int(v.shape[0]), int(v.shape[1])
                    sub = v[:MAX_ROWS, :MAX_COLS].tolist()
                    cols = ["row"] + [str(c) for c in range(min(nc, MAX_COLS))]
                    rows = [[str(r)] + [safe_str(x, 60) for x in row] for r, row in enumerate(sub)]
                    entry["table"] = {
                        "columns": cols,
                        "rows": rows,
                        "totalRows": nr,
                        "totalCols": nc,
                        "truncated": nr > MAX_ROWS or nc > MAX_COLS
                    }
            elif isinstance(v, (int, float, bool, str, complex)):
                entry["category"] = "Scalar"
                entry["shape"] = str(len(v)) if isinstance(v, str) else "1"
            elif isinstance(v, dict):
                entry["category"] = "Dict"
                entry["shape"] = f"len={len(v)}"
                items = list(v.items())[:MAX_ROWS]
                entry["table"] = {
                    "columns": ["key", "type", "value"],
                    "rows": [[safe_str(dk, 60), type(dv).__name__, safe_str(dv, 100)] for dk, dv in items],
                    "totalRows": len(v),
                    "totalCols": 3,
                    "truncated": len(v) > MAX_ROWS
                }
            elif isinstance(v, (list, tuple, set)):
                entry["category"] = "List"
                entry["shape"] = f"len={len(v)}"
                items = list(v)[:MAX_ROWS]
                entry["table"] = {
                    "columns": ["index", "type", "value"],
                    "rows": [[str(i), type(iv).__name__, safe_str(iv, 100)] for i, iv in enumerate(items)],
                    "totalRows": len(v),
                    "totalCols": 3,
                    "truncated": len(v) > MAX_ROWS
                }
        except Exception:
            pass
        out.append(entry)
    return out

def execute_code(code, file_name="", first_line=1):
    global exec_count
    exec_count += 1
    name = file_name or f"<{current_cell_id or 'cell'}>"
    t0 = time.perf_counter()
    old_out, old_err = sys.stdout, sys.stderr
    sys.stdout = StreamForwarder("stdout")
    sys.stderr = StreamForwarder("stderr")
    ok = True
    result_text = None
    err_name = None
    err_val = None
    tb_lines = []
    try:
        # blank lines first: every line number is the file's, a syntax error's too
        tree = ast.parse("\n" * max(0, first_line - 1) + code, filename=name, mode="exec")
        last_expr = None
        if tree.body and isinstance(tree.body[-1], ast.Expr):
            last_expr = ast.Expression(body=tree.body.pop().value)
            ast.fix_missing_locations(last_expr)
        if tree.body:
            compiled = compile(tree, filename=name, mode="exec")
            exec(compiled, user_ns, user_ns)
        if last_expr is not None:
            eval_compiled = compile(last_expr, filename=name, mode="eval")
            val = eval(eval_compiled, user_ns, user_ns)
            if val is not None:
                result_text = safe_str(val, MAX_RESULT)
        ensure_matplotlib_hook()
        capture_matplotlib_figures()
    except BaseException as exc:          # also SystemExit and KeyboardInterrupt: the kernel goes on
        ok = False
        err_name = type(exc).__name__
        err_val = str(exc)
        if isinstance(exc, SyntaxError):
            tb_lines = traceback.format_exception_only(type(exc), exc)
        else:
            tb_lines = list(_person_traceback(exc).format())
        tb_lines = "".join(tb_lines).splitlines()
        emit({"type": "stream", "id": current_req_id, "stream": "stderr", "text": "\n".join(tb_lines) + "\n"})
    finally:
        sys.stdout, sys.stderr = old_out, old_err
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return ok, exec_count, elapsed_ms, result_text, err_name, err_val, tb_lines

def main():
    global current_req_id, current_cell_id
    folder = os.environ.get("LEAF_KERNEL_PATH", "")
    if folder and folder not in sys.path:
        sys.path.insert(0, folder)          # as python file.py would: the folder's own modules
    for raw_line in sys.stdin:
        raw_line = raw_line.strip()
        if not raw_line:
            continue
        try:
            req = json.loads(raw_line)
        except Exception:
            continue
        op = req.get("op", "")
        current_req_id = req.get("id", "")
        current_cell_id = req.get("cellId", "")
        if op == "ping":
            emit({"type": "pong", "id": current_req_id})
        elif op == "shutdown":
            break
        elif op == "inspect":
            emit({"type": "inspect_done", "id": current_req_id, "variables": inspect_namespace()})
        elif op == "exec":
            code = req.get("code", "")
            want_inspect = bool(req.get("inspect", True))
            ok, cnt, ms, res_txt, en, ev, tb = execute_code(code, req.get("file", ""), int(req.get("line", 1) or 1))
            payload = {
                "type": "exec_done",
                "id": current_req_id,
                "ok": ok,
                "executionCount": cnt,
                "elapsedMs": round(ms, 2),
                "resultText": res_txt,
                "errorName": en,
                "errorValue": ev,
                "traceback": tb
            }
            if want_inspect:
                payload["variables"] = inspect_namespace()
            emit(payload)

if __name__ == "__main__":
    main()
""";
}
