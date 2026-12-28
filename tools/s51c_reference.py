"""Generate a fresh Tk formula raster answer for the S5.1c comparison."""
import os
import sys
import json
import subprocess
from pathlib import Path
from PIL import Image, ImageOps, ImageEnhance

root = Path(os.environ["LEAF_TK_ROOT"])
sys.path.insert(0, str(root))
from annotation_utils import Annotation, _ink_bitmap
from formula_tools import ink_strokes_as_image, propose_fraction_from_strokes, propose_formula
from glyphsense_v79 import GlyphFactory


def ink_object(points, x0, y0, x1, y1, width=2.0):
    """Use the same synthetic formula stroke coordinates as T123."""
    w, h = max(x1 - x0, .006), max(y1 - y0, .006)
    return dict(x=x0 + w / 2, y=y0 + h / 2, w=w, h=h,
                stroke_width=width, brush="pen", angle=0,
                points=[[(px - x0) / w, (py - y0) / h] for px, py in points])


def digit_ink(symbol, cx, cy, size):
    output = []
    for stroke in GlyphFactory.make(symbol, seed=2, reverse=False, shuffle=False):
        points = [(cx - size / 2 + x * size, cy - size / 2 + y * size) for x, y in stroke]
        xs, ys = [p[0] for p in points], [p[1] for p in points]
        output.append(ink_object(points, min(xs), min(ys), max(xs), max(ys), 3.0))
    return output


def main():
    folder = Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    cases = {
        "one-point": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pen", angle=0, points=[[.5, .5]])],
        "straight": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pen", angle=0,
                          points=[[.15, .2], [.85, .8]])],
        "curve": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pen", angle=0,
                       points=[[.1, .2], [.5, .8], [.9, .2]])],
        "pressure": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pen", angle=0,
                          points=[[.1, .2, .45], [.5, .8, 1.25], [.9, .2, .8]])],
        "pencil": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pencil", angle=0,
                        points=[[.15, .2], [.85, .8]])],
        "highlighter": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=8, brush="highlighter", angle=0,
                             points=[[.15, .2], [.85, .8]])],
        "angled": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=3, brush="pen", angle=30,
                       points=[[.15, .2], [.85, .8]])],
        "thin": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=.2, brush="pen", angle=0,
                     points=[[.1, .1], [.8, .3], [.3, .9]])],
        "thick": [dict(x=.5, y=.5, w=.1, h=.1, stroke_width=24, brush="pen", angle=0,
                      points=[[.1, .1], [.8, .3], [.3, .9]])],
        "edge": [dict(x=.015, y=.02, w=.05, h=.06, stroke_width=5, brush="pen", angle=0,
                     points=[[0, 0], [1, 1]])],
        "many": [dict(x=.2 + i * .05, y=.3 + i * .04, w=.03, h=.04,
                      stroke_width=2, brush="pen", angle=0,
                      points=[[.1, .2], [.9, .8]]) for i in range(12)],
        "fraction-1-2": digit_ink("1", .30, .30, .05)
            + [ink_object([(.27, .34), (.33, .34)], .27, .3395, .33, .3405)]
            + digit_ink("2", .30, .38, .05),
        "fraction-12-34": digit_ink("1", .25, .30, .05) + digit_ink("2", .34, .30, .05)
            + [ink_object([(.21, .34), (.39, .34)], .21, .3395, .39, .3405)]
            + digit_ink("3", .25, .38, .05) + digit_ink("4", .34, .38, .05),
        "single-7": digit_ink("7", .50, .50, .08),
        "x+1=2": digit_ink("x", .35, .60, .05) + digit_ink("+", .42, .60, .05)
            + digit_ink("1", .49, .60, .05) + digit_ink("=", .56, .60, .05)
            + digit_ink("2", .63, .60, .05),
        "t123-fraction-3-4": digit_ink("3", .55, .50, .06)
            + [ink_object([(.51, .545), (.59, .545)], .51, .5445, .59, .5455)]
            + digit_ink("4", .55, .59, .06),
        "t123-x-plus-1": digit_ink("x", .40, .60, .05) + digit_ink("+", .46, .60, .05)
            + digit_ink("1", .52, .60, .05),
    }
    (folder / "cases.json").write_text(json.dumps(cases), encoding="utf-8")
    executable = os.environ.get("TESSERACT_CMD", "")
    if not Path(executable).is_file():
        raise RuntimeError("TESSERACT_CMD must point to the installed Tesseract executable")
    results = {}
    for name, items in cases.items():
        annotations = [Annotation(id=f"s{i}", page_uid="p", kind="ink", **item).clamped()
                       for i, item in enumerate(items)]
        for i, annotation in enumerate(annotations):
            w = max(6, int(annotation.w * 900))
            h = max(6, int(annotation.h * 1200))
            if max(w, h) > 2000:
                factor = 2000 / max(w, h)
                w, h = max(6, int(w * factor)), max(6, int(h * factor))
            sw = max(1, round(annotation.stroke_width * 900 / 650))
            smooth = w * h <= 550_000 and max(w, h) <= 1600
            scale = 2 if smooth else 1
            high = _ink_bitmap(annotation, w * scale, h * scale, sw * scale)
            low = high.resize((w, h), Image.Resampling.LANCZOS) if smooth else high
            prefix = folder / f"{name}-{i}"
            prefix.with_suffix(".stage.json").write_text(json.dumps(dict(w=w, h=h, sw=sw, scale=scale)), encoding="utf-8")
            prefix.with_suffix(".high.alpha").write_bytes(high.getchannel("A").tobytes())
            prefix.with_suffix(".low.alpha").write_bytes(low.getchannel("A").tobytes())
        image = ink_strokes_as_image(annotations)
        (folder / f"{name}.size").write_text(f"{image.width}x{image.height}", encoding="utf-8")
        (folder / f"{name}.rgb").write_bytes(image.tobytes())
        gray = ImageOps.grayscale(image)
        contrasted = ImageEnhance.Contrast(gray).enhance(2)
        (folder / f"{name}.gray").write_bytes(gray.tobytes())
        (folder / f"{name}.contrast").write_bytes(contrasted.tobytes())
        if contrasted.width < 800:
            scale = min(4, max(2, round(800 / max(contrasted.width, 1))))
            contrasted = contrasted.resize((contrasted.width * scale, contrasted.height * scale),
                                            Image.Resampling.LANCZOS)
        (folder / f"{name}.ocr.size").write_text(f"{contrasted.width}x{contrasted.height}", encoding="utf-8")
        (folder / f"{name}.ocr.pixels").write_bytes(contrasted.tobytes())
        contrasted.save(folder / f"{name}.png")
        if name.startswith("fraction-"):
            for i, annotation in enumerate(annotations):
                single = ink_strokes_as_image([annotation])
                (folder / f"{name}-{i}.size").write_text(f"{single.width}x{single.height}", encoding="utf-8")
                (folder / f"{name}-{i}.rgb").write_bytes(single.tobytes())
        calls = []
        original_run = subprocess.run

        def traced_run(arguments, **kwargs):
            call_index = len(calls)
            with Image.open(arguments[1]) as source:
                source.load()
                (folder / f"{name}.call{call_index}.pixels").write_bytes(source.convert("L").tobytes())
                (folder / f"{name}.call{call_index}.size").write_text(
                    f"{source.width}x{source.height}", encoding="utf-8")
            result = original_run(arguments, **kwargs)
            calls.append(dict(arguments=["<png>", *arguments[2:]], raw=result.stdout.decode("utf-8", errors="replace")))
            return result

        try:
            subprocess.run = traced_run
            structured, detected = propose_fraction_from_strokes(annotations, executable)
            guess = structured
            if not guess:
                raw = propose_formula(image, executable)
                guess = raw if ("/" in raw or (not detected and (len(annotations) == 1 or not raw.isdigit()))) else ""
        finally:
            subprocess.run = original_run
        results[name] = dict(guess=guess, detected=bool(detected), calls=calls)
    (folder / "formula-results.json").write_text(json.dumps(results), encoding="utf-8")


if __name__ == "__main__":
    main()
