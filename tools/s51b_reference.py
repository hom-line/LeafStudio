"""Generate S5.1b synthetic images and genuine Tesseract TSV parser answers.

Use LEAF_TK_ROOT to import the unchanged Tk ocr_multilang implementation.
APPDATA and LOCALAPPDATA must point to isolated worktree folders when running.
"""
from __future__ import annotations

import json
import io
import os
from pathlib import Path
import struct
import subprocess
import sys
import shutil

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parents[1]
# S5.1t: only the Tk answers need the Tk copy; --compare-png runs without it
TK = Path(os.environ.get("LEAF_TK_ROOT") or "")
if os.environ.get("LEAF_TK_ROOT"):
    sys.path.insert(0, str(TK))
    import ocr_multilang  # noqa: E402


def font(name: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(str(Path("C:/Windows/Fonts") / name), size)


def make_images(folder: Path) -> dict[str, tuple[Image.Image, str, int]]:
    en = font("arial.ttf", 42)
    zh = font("msjh.ttc", 42)
    images = {}

    image = Image.new("RGB", (720, 260), "white")
    draw = ImageDraw.Draw(image)
    draw.text((35, 28), "English OCR words 123", font=en, fill="black")
    draw.text((35, 110), "Second line for testing", font=en, fill="black")
    images["english"] = (image, "eng", 3)

    image = Image.new("RGB", (720, 270), "white")
    draw = ImageDraw.Draw(image)
    draw.text((35, 30), "繁體中文辨識", font=zh, fill="black")
    draw.text((35, 115), "中文 English 123", font=zh, fill="black")
    images["mixed"] = (image, "chi_tra+eng", 3)

    image = Image.new("RGB", (720, 290), "white")
    draw = ImageDraw.Draw(image)
    draw.rectangle((25, 20, 690, 265), outline="black", width=3)
    draw.line((25, 138, 690, 138), fill="black", width=3)
    draw.text((45, 45), "Table row one", font=en, fill="black")
    draw.text((45, 162), "Table row two", font=en, fill="black")
    images["table"] = (image, "eng", 4)

    images["rotated"] = (images["english"][0].rotate(90, expand=True), "eng", 3)

    return images


def make_png_modes(folder: Path) -> None:
    rgb = Image.new("RGB", (17, 13), (24, 91, 178))
    rgb.save(folder / "rgb_dpi.png", dpi=(300, 300))
    rgba = Image.new("RGBA", (17, 13), (24, 91, 178, 87))
    rgba.save(folder / "rgba.png")
    rgb.convert("L").save(folder / "gray.png")
    rgba.convert("LA").save(folder / "gray_alpha.png")
    rgb.convert("P").save(folder / "palette.png")
    rgb.convert("1").save(folder / "bilevel.png")
    Image.new("I;16", (17, 13), 513).save(folder / "gray16.png")


def compare_png(source: Path, actual: Path) -> None:
    with Image.open(source) as image:
        expected = io.BytesIO()
        image.save(expected, "PNG")
    with Image.open(io.BytesIO(expected.getvalue())) as pillow, Image.open(actual) as candidate:
        assert candidate.mode == pillow.mode, f"mode: {candidate.mode} != {pillow.mode}"
        assert candidate.size == pillow.size, f"size: {candidate.size} != {pillow.size}"
        assert candidate.tobytes() == pillow.tobytes(), "pixel bytes differ"
    assert b"pHYs" not in actual.read_bytes(), "pHYs remains"


def make_ocr_answers(folder: Path, output: Path) -> None:
    sys.path.insert(0, str(TK / "algo"))
    import algo_ops
    import ink_ops

    scratch = ROOT / "tmp" / "s51b_reference"
    scratch.mkdir(parents=True, exist_ok=True)
    answers = {}
    for name in ("english", "mixed", "table", "rotated"):
        shutil.copyfile(folder / f"{name}.png", scratch / f"{name}.png")
        request = {"Image": f"{name}.png", "Languages": "chi_tra+eng" if name == "mixed" else "eng"}
        if name == "table":
            request["Layout"] = "column"
        answers[name] = algo_ops.ocr(str(scratch), request)
    for name, image, box, preset in (
        ("region_english", "english", [0.5, 0.5, 0.95, 0.95], "英文 English"),
        ("region_mixed", "mixed", [0.5, 0.5, 0.95, 0.95], "繁體中文＋英文"),
        ("region_auto", "mixed", [0.5, 0.5, 0.95, 0.95], "自動分析文字系統（實驗／Tesseract）"),
    ):
        answers[name] = ink_ops.ocr_region(str(scratch), {"Image": f"{image}.png", "Box": box, "Preset": preset})
    try:
        ink_ops.ocr_region(str(scratch), {"Image": "english.png", "Box": [0.5, 0.5, 0.001, 0.001], "Preset": "英文 English"})
    except algo_ops.OpError as error:
        answers["region_small"] = {"code": error.code}
    output.write_text(json.dumps(answers, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    for name, answer in answers.items():
        print(f"{name}: {len(answer.get('lines', []))} lines" if "lines" in answer else f"{name}: {answer}")


def main() -> None:
    if len(sys.argv) == 4 and sys.argv[1] == "--compare-png":
        compare_png(Path(sys.argv[2]), Path(sys.argv[3]))
        return
    folder = ROOT / "app" / "Shell.Tests" / "Samples" / "s51b"
    if len(sys.argv) >= 2 and sys.argv[1] == "--ocr-answers":
        make_ocr_answers(folder, Path(sys.argv[2]) if len(sys.argv) > 2 else folder / "ocr_answers.json")
        return
    folder.mkdir(parents=True, exist_ok=True)
    make_png_modes(folder)
    exe = os.environ["TESSERACT_CMD"]
    for name, (image, languages, psm) in make_images(folder).items():
        png = folder / f"{name}.png"
        image.save(png, "PNG")
        result = subprocess.run(
            [exe, str(png), "stdout", "-l", languages, "--psm", str(psm), "tsv"],
            capture_output=True, check=True,
        )
        tsv = result.stdout.decode("utf-8-sig")
        (folder / f"{name}.tsv").write_text(tsv, encoding="utf-8", newline="\n")
        answers = {}
        for threshold in (0.25, 0.45):
            lines = ocr_multilang.parse_tesseract_tsv(tsv, min_conf=threshold)
            answers[str(threshold)] = [
                {
                    "text": line["text"],
                    "box": line["box"],
                    "confidence_bits": f"{struct.unpack('>Q', struct.pack('>d', line['confidence']))[0]:016x}",
                }
                for line in lines
            ]
        (folder / f"{name}.json").write_text(
            json.dumps(answers, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n"
        )
        print(f"{name}: {len(tsv.splitlines()) - 1} TSV rows; "
              f"{len(answers['0.25'])}/{len(answers['0.45'])} lines")


if __name__ == "__main__":
    main()
