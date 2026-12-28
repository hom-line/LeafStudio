"""Fresh GlyphSense memory/capture answers in isolated worktree tmp directories."""
import base64
import json
import os
from pathlib import Path
import sqlite3
import sys

REPO = Path(__file__).resolve().parents[1]


def inspect(base):
    # S6.20 (R5 A): Leaf Studio keeps the memory in "Leaf Studio"; the frozen Python run (below) used "DuplexScanPDF"
    data = base / "appdata" / "Leaf Studio"
    if not data.is_dir():
        data = base / "appdata" / "DuplexScanPDF"
    result = {}
    for name in ("glyphsense_v79_settings.json", "glyphsense_board_settings.json",
                 "glyphsense_my_characters.json", "glyphsense_confirmed_templates.json"):
        file = data / name
        result[name] = base64.b64encode(file.read_bytes()).decode("ascii") if file.exists() else None
    for name, table, columns in (("glyphsense_v79.sqlite3", "examples", "id,label,strokes,created_at"),
                                 ("glyphsense_phrases_v797.sqlite3", "phrases", "phrase,uses,updated")):
        file = data / name
        if file.exists():
            with sqlite3.connect(str(file), timeout=2) as db:
                schema = db.execute("SELECT sql FROM sqlite_master WHERE type='table' AND name=?", (table,)).fetchone()
                rows = db.execute(f"SELECT {columns} FROM {table}").fetchall()
            result[name] = {"schema": schema[0], "rows": rows}
        else:
            result[name] = None
    return result


def actions():
    simple = [[[0.0, 0.0], [0.123456789, 0.987654321], [1.0, 1.0]]]
    cases = [
        {"op": "status"},
        {"op": "glyph", "label": " A ", "strokes": simple},
        {"op": "status"},
        {"op": "glyph", "label": "字" * 32, "strokes": [[[0.5, 0.5]]]},
        {"op": "glyph", "label": "字" * 33, "strokes": simple},
        {"op": "glyph", "label": "🙂" * 32, "strokes": simple},
        {"op": "glyph", "label": "🙂" * 33, "strokes": simple},
        {"op": "glyph", "label": "   ", "strokes": simple},
        {"op": "glyph", "label": "甲", "strokes": [[[0.0, 1.0]] for _ in range(256)]},
        {"op": "glyph", "label": "乙", "strokes": [[[i / 4999, 1 - i / 4999] for i in range(5000)]]},
        {"op": "glyph", "label": "丙", "strokes": [[[0.5, 0.5]] for _ in range(257)]},
        {"op": "glyph", "label": "丁", "strokes": [[[0.5, 0.5] for _ in range(5001)]]},
        {"op": "glyph", "label": "戊", "strokes": [[[1.01, 0.5]]]},
        {"op": "enable", "value": False},
        {"op": "glyph", "label": "己", "strokes": simple},
        {"op": "phrase", "text": "你好"},
        {"op": "status"},
        {"op": "enable", "value": True},
        {"op": "phrase", "text": "你好"},
        {"op": "phrase", "text": "你好"},
        {"op": "phrase", "text": "你好世界"},
        {"op": "phrase", "text": "hello world"},
        {"op": "predict", "prefix": "你"},
        {"op": "predict", "prefix": "he"},
        {"op": "predict", "prefix": "x" * 301},
        {"op": "phrase", "text": "中" * 300},
        {"op": "phrase", "text": "中" * 301},
        {"op": "phrase", "text": "a\x01b"},
        {"op": "status"},
        {"op": "setting", "key": "steady_input", "value": False},
        {"op": "setting", "key": "handfont_insert", "value": False},
        {"op": "setting", "key": "invalid", "value": True},
        {"op": "status"},
        {"op": "corrupt_board"},
        {"op": "status"},
        {"op": "setting", "key": "steady_input", "value": True},
        {"op": "corrupt_settings"},
        {"op": "status"},
        {"op": "enable", "value": True},
        {"op": "capture_export", "strokes": simple, "canvas": [760, 245], "label": "A", "confirmed": True},
        {"op": "capture_export_unconfirmed", "strokes": simple, "canvas": [760, 245], "label": "ignored", "confirmed": False},
        {"op": "capture_export_bad_canvas", "strokes": simple, "canvas": [79, 245]},
        {"op": "capture_export_bad_point", "strokes": [[[1.01, 0.5]]], "canvas": [760, 245]},
        {"op": "capture_export_empty", "strokes": [], "canvas": [760, 245]},
        {"op": "capture_import", "canvas": [380, 245]},
        {"op": "capture_import_bad_canvas", "canvas": [79, 245]},
        {"op": "capture_invalid_json"},
        {"op": "capture_bad_schema"},
        {"op": "capture_bool_point"},
        {"op": "capture_null_label"},
        {"op": "capture_oversize"},
        {"op": "seed_extras"},
        {"op": "clear"},
        {"op": "status"},
        {"op": "phrases_clear"},
        {"op": "status"},
    ]
    return cases


def run(base):
    base.mkdir(parents=True, exist_ok=True)
    for folder in ("appdata", "local", "temp", "work"):
        (base / folder).mkdir(exist_ok=True)
    os.environ.update(APPDATA=str((base / "appdata").resolve()),
                      LOCALAPPDATA=str((base / "local").resolve()),
                      TEMP=str((base / "temp").resolve()), TMP=str((base / "temp").resolve()),
                      PYTHONDONTWRITEBYTECODE="1")
    sys.path.insert(0, str(REPO / "algo"))
    sys.path.insert(0, str(REPO))
    import handwriting_ops as hw
    from algo_ops import OpError
    manifest = actions()
    (base / "actions.json").write_text(json.dumps(manifest, ensure_ascii=False), encoding="utf-8")
    results = []
    work = (base / "work").resolve()
    data = base / "appdata" / "DuplexScanPDF"
    for action in manifest:
        op = action["op"]
        try:
            if op == "glyph":
                value = hw.remember(work, {"Kind": "glyph", "Text": action["label"], "Strokes": action["strokes"]})
            elif op == "phrase":
                value = hw.remember(work, {"Kind": "phrase", "Text": action["text"]})
            elif op in ("status", "clear", "predict", "setting", "enable", "phrases_clear"):
                req = {"Action": {"phrases_clear": "phrases-clear"}.get(op, op)}
                if op == "predict": req["Prefix"] = action["prefix"]
                if op == "setting": req.update(Key=action["key"], Value=action["value"])
                if op == "enable": req["Enabled"] = action["value"]
                value = hw.memory_command(work, req)
            elif op == "corrupt_board":
                data.mkdir(exist_ok=True)
                (data / "glyphsense_board_settings.json").write_bytes(b"{bad")
                value = {}
            elif op == "corrupt_settings":
                data.mkdir(exist_ok=True)
                (data / "glyphsense_v79_settings.json").write_bytes(b"{bad")
                value = {}
            elif op == "seed_extras":
                data.mkdir(exist_ok=True)
                (data / "glyphsense_my_characters.json").write_bytes(b'{"characters": "\xe4\xbd\xa0", "uploaded": false}')
                (data / "glyphsense_confirmed_templates.json").write_bytes(b'{"schema": "fixture"}')
                value = {}
            elif op.startswith("capture_export"):
                value = hw.capture(work, {"Action": "export", "Strokes": action["strokes"],
                                          "Canvas": action["canvas"], "Label": action.get("label", ""),
                                          "Confirmed": action.get("confirmed", False),
                                          "Output": "capture.json" if op == "capture_export" else
                                                    "capture-unconfirmed.json" if op == "capture_export_unconfirmed" else "bad-export.json"})
                value = {"size": value["size"]}
            elif op.startswith("capture_"):
                name = "capture.json"
                if op == "capture_invalid_json":
                    name = "bad.json"; (work / name).write_bytes(b"{bad")
                elif op == "capture_bad_schema":
                    name = "bad-schema.json"; (work / name).write_text('{"schema":"x"}', encoding="utf-8")
                elif op == "capture_bool_point":
                    name = "bool.json"; (work / name).write_text(json.dumps({"schema":"duplexscanpdf.glyphsense.ink-sample.v1",
                        "canvas_size":[760,245], "strokes":[[[True,0.5]]]}), encoding="utf-8")
                elif op == "capture_null_label":
                    name = "null-label.json"; (work / name).write_text(json.dumps({"schema":"duplexscanpdf.glyphsense.ink-sample.v1",
                        "canvas_size":[760,245], "strokes":[[[0.5,0.5]]], "label":None}), encoding="utf-8")
                elif op == "capture_oversize":
                    name = "large.json"; (work / name).write_bytes(b" " * 8_000_001)
                value = hw.capture(work, {"Action": "import", "Input": name, "Canvas": action.get("canvas", [760, 245])})
            else:
                raise AssertionError(op)
        except OpError as error:
            value = {"code": error.code}
        results.append({"value": value, "files": inspect(base)})
    (base / "reference.json").write_text(json.dumps(results, ensure_ascii=False), encoding="utf-8")


if __name__ == "__main__":
    if sys.argv[1] == "--inspect":
        print(json.dumps(inspect(Path(sys.argv[2])), ensure_ascii=False))
    elif sys.argv[1] == "--import":
        sys.path.insert(0, str(REPO / "algo"))
        sys.path.insert(0, str(REPO))
        import handwriting_ops as hw
        work = Path(sys.argv[2]).resolve()
        answer = hw.capture(work, {"Action": "import", "Input": "capture.json",
                                   "Canvas": [int(sys.argv[3]), int(sys.argv[4])]})
        print(json.dumps(answer, ensure_ascii=False))
    else:
        run(Path(sys.argv[1]))
