"""Generate fixed Pillow 13.0.0 JPEG references for S5.1a in an isolated profile."""

import hashlib
import io
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PROFILE = ROOT / "tmp" / "s51a" / "python-profile"
os.environ["APPDATA"] = str(PROFILE / "appdata")
os.environ["LOCALAPPDATA"] = str(PROFILE / "localappdata")
os.environ["PYTHONDONTWRITEBYTECODE"] = "1"
Path(os.environ["APPDATA"]).mkdir(parents=True, exist_ok=True)
Path(os.environ["LOCALAPPDATA"]).mkdir(parents=True, exist_ok=True)

from PIL import Image, ImageEnhance, ImageFile, ImageFilter, ImageOps, features  # noqa: E402
from PIL.TiffImagePlugin import ImageFileDirectory_v2  # noqa: E402
import PIL  # noqa: E402
sys.path.insert(0, str(ROOT))
from dsp_core import export_plan  # noqa: E402

if PIL.__version__ != "13.0.0" or not features.check_feature("libjpeg_turbo"):
    raise RuntimeError("Requires Pillow 13.0.0 with libjpeg-turbo")
ImageFile.MAXBLOCK = 1_000_000

DEST = ROOT / "app" / "Imaging.Tests" / "fixtures" / "s51a"
DEST.mkdir(parents=True, exist_ok=True)


def rgb_bytes(width: int, height: int, pattern: str) -> bytes:
    out = bytearray()
    for y in range(height):
        for x in range(width):
            if pattern == "gray":
                rgb = (128, 128, 128)
            elif pattern == "gradient":
                rgb = ((x * 37 + y * 7) & 255,
                       (x * 11 + y * 53) & 255,
                       (x * 71 + y * 13) & 255)
            elif pattern == "checker":
                rgb = (255, 19, 0) if (x + y) & 1 else (0, 103, 255)
            elif pattern == "noise":
                z = (x * 1664525 + y * 1013904223 + (x ^ y) * 69069) & 0xffffffff
                rgb = (z & 255, (z >> 8) & 255, (z >> 16) & 255)
            else:
                raise ValueError(pattern)
            out.extend(rgb)
    return bytes(out)


cases = [
    ("gray-1x1", 1, 1, "gray", 300),
    ("gradient-8x8", 8, 8, "gradient", 300),
    ("gradient-9x7", 9, 7, "gradient", 300),
    ("checker-17x11", 17, 11, "checker", 96),
    ("noise-16x16", 16, 16, "noise", 300),
    ("noise-31x17", 31, 17, "noise", 300),
    ("gradient-64x40", 64, 40, "gradient", 300),
    ("noise-128x128", 128, 128, "noise", 96),
    ("gradient-255x31", 255, 31, "gradient", 300),
    ("noise-257x239", 257, 239, "noise", 300),
]
manifest = {"pillow": PIL.__version__, "libjpeg_turbo": True, "cases": []}
for name, width, height, pattern, dpi in cases:
    rgb = rgb_bytes(width, height, pattern)
    image = Image.frombytes("RGB", (width, height), rgb)
    jpeg_path = DEST / f"{name}.jpg"
    png_path = DEST / f"{name}.png"
    image.save(jpeg_path, format="JPEG", quality=92, subsampling=0,
               optimize=True, dpi=(dpi, dpi))
    image.save(png_path, format="PNG")
    jpeg = jpeg_path.read_bytes()
    png = png_path.read_bytes()
    decoded = Image.open(io.BytesIO(jpeg)).convert("RGB").tobytes()
    files = {"rgb": rgb, "jpg": jpeg, "png": png, "decoded.rgb": decoded}
    for suffix, content in files.items():
        (DEST / f"{name}.{suffix}").write_bytes(content)
    manifest["cases"].append({
        "name": name, "width": width, "height": height, "dpi": dpi,
        "files": {suffix: hashlib.sha256(content).hexdigest()
                  for suffix, content in files.items()},
    })

levels = {"light": (1.12, 1.08), "standard": (1.28, 1.18),
          "high": (1.38, 1.26)}
pipeline_cases = [
    ("gradient-up", 9, 7, 17, 13, "gradient", "standard"),
    ("checker-up", 17, 11, 27, 19, "checker", "light"),
    ("noise-down", 31, 17, 23, 9, "noise", "high"),
    ("gray-same", 8, 8, 8, 8, "gray", "standard"),
    ("gradient-large", 64, 40, 128, 80, "gradient", "high"),
]
manifest["pipeline_cases"] = []
for name, width, height, target_width, target_height, pattern, level in pipeline_cases:
    image = Image.frombytes("RGB", (width, height), rgb_bytes(width, height, pattern))
    resized = image.resize((target_width, target_height), Image.Resampling.LANCZOS)
    contrast = ImageEnhance.Contrast(resized).enhance(levels[level][0])
    sharp = ImageEnhance.Sharpness(contrast).enhance(levels[level][1])
    stages = {"input": image.tobytes(), "resize": resized.tobytes(),
              "contrast": contrast.tobytes(), "sharp": sharp.tobytes()}
    if level == "high":
        stages["gaussian"] = sharp.filter(ImageFilter.GaussianBlur(1.05)).tobytes()
        stages["unsharp"] = sharp.filter(ImageFilter.UnsharpMask(
            radius=1.05, percent=115, threshold=4)).tobytes()
    for stage, content in stages.items():
        (DEST / f"{name}.{stage}.rgb").write_bytes(content)
    manifest["pipeline_cases"].append({
        "name": name, "width": width, "height": height,
        "target_width": target_width, "target_height": target_height,
        "level": level,
        "files": {stage: hashlib.sha256(content).hexdigest()
                  for stage, content in stages.items()},
    })

decode_images = []
base = Image.frombytes("RGB", (17, 11), rgb_bytes(17, 11, "gradient"))
decode_images.append(("jpeg420", base, "JPEG", {"quality": 85, "subsampling": 2}))
rgba = Image.new("RGBA", base.size)
rgba.putdata([(r, g, b, (x * 37 + y * 91) & 255)
              for y in range(11) for x in range(17)
              for r, g, b in [base.getpixel((x, y))]])
decode_images.append(("rgba", rgba, "PNG", {}))
gray = base.convert("L")
decode_images.append(("gray", gray, "PNG", {}))
la = gray.convert("LA")
la.putalpha(Image.frombytes("L", base.size, bytes((x * 13 + y * 41) & 255
                                                 for y in range(11) for x in range(17))))
decode_images.append(("gray-alpha", la, "PNG", {}))
palette = Image.new("P", base.size)
palette.putpalette(bytes(i for i in range(256) for _ in range(3)))
palette.putdata([(x * 13 + y * 41) & 255 for y in range(11) for x in range(17)])
decode_images.append(("palette", palette, "PNG", {}))
gray16 = Image.frombytes("I;16", base.size,
                         b"".join(((x * 1511 + y * 4099) & 65535).to_bytes(2, "little")
                                  for y in range(11) for x in range(17)))
decode_images.append(("cmyk", base.convert("CMYK"), "JPEG", {"quality": 92}))
decode_images.append(("gray16", gray16, "PNG", {}))
exif = Image.Exif()
exif[274] = 6
decode_images.append(("orientation6", base, "JPEG", {"quality": 92, "exif": exif}))
manifest["decode_cases"] = []
for name, image, format_name, options in decode_images:
    ext = "jpg" if format_name == "JPEG" else "png"
    path = DEST / f"decode-{name}.{ext}"
    image.save(path, format=format_name, **options)
    encoded = path.read_bytes()
    with Image.open(io.BytesIO(encoded)) as readback:
        upright = ImageOps.exif_transpose(readback).convert("RGB")
        expected = upright.tobytes()
        width, height = upright.size
    (DEST / f"decode-{name}.rgb").write_bytes(expected)
    manifest["decode_cases"].append({
        "name": name, "extension": ext, "width": width, "height": height,
        "encoded_sha256": hashlib.sha256(encoded).hexdigest(),
        "rgb_sha256": hashlib.sha256(expected).hexdigest(),
    })

tiff_cases = [
    ("rgb-none", base, "raw", (300, 200), 1),
    ("rgb-lzw", base, "tiff_lzw", None, 1),
    ("rgb-packbits", base, "packbits", (96, 96), 1),
    ("rgb-deflate", base, "tiff_adobe_deflate", (72, 144), 1),
    ("gray-lzw", gray, "tiff_lzw", (300, 300), 1),
    ("bilevel-g4", gray.convert("1"), "group4", (200, 200), 1),
    ("rgba-none", rgba, "raw", (150, 150), 1),
    ("palette-none", palette, "raw", None, 1),
    ("gray16-none", gray16, "raw", (240, 300), 1),
    ("oriented-rgb", base, "raw", (300, 200), 6),
    ("multipage-first", base, "tiff_lzw", (300, 300), 1),
]
manifest["tiff_cases"] = []
for name, image, compression, dpi, orientation in tiff_cases:
    path = DEST / f"tiff-{name}.tif"
    options = {"compression": compression}
    if dpi is not None:
        options["dpi"] = dpi
    if orientation != 1:
        ifd = ImageFileDirectory_v2()
        ifd[274] = orientation
        options["tiffinfo"] = ifd
    if name == "multipage-first":
        options["save_all"] = True
        options["append_images"] = [Image.new("RGB", base.size, (255, 0, 255))]
    image.save(path, format="TIFF", **options)
    info = export_plan.image_page_info(path)
    shown = export_plan.load_display_image(path)
    kind, pixels, width, height = export_plan.pixels_item(shown)
    rgb = shown.convert("RGB").tobytes()
    (DEST / f"tiff-{name}.pixels").write_bytes(pixels)
    (DEST / f"tiff-{name}.rgb").write_bytes(rgb)
    manifest["tiff_cases"].append({
        "name": name, "kind": kind, "width": width, "height": height,
        "orientation": info["orientation"],
        "stored_width": info["pixels"][0], "stored_height": info["pixels"][1],
        "page_width": info["size"][0], "page_height": info["size"][1],
        "jpeg": info["jpeg"], "files": {
            "tif": hashlib.sha256(path.read_bytes()).hexdigest(),
            "pixels": hashlib.sha256(pixels).hexdigest(),
            "rgb": hashlib.sha256(rgb).hexdigest(),
        },
    })
page_cases = [
    ("png-plain", base, "PNG", {}),
    ("png-dpi", base, "PNG", {"dpi": (200, 300)}),
    ("png-rgba", rgba, "PNG", {"dpi": (144, 72)}),
    ("png-la", la, "PNG", {}),
    ("png-palette", palette, "PNG", {}),
    ("png-gray16", gray16, "PNG", {}),
    ("png-palette-alpha", palette, "PNG", {"transparency": 13}),
    ("jpeg-jfif", base, "JPEG", {"dpi": (240, 120), "quality": 92}),
    ("jpeg-gray", gray, "JPEG", {"dpi": (96, 96)}),
    ("jpeg-cmyk", base.convert("CMYK"), "JPEG", {"quality": 92}),
    ("webp-rgb", base, "WEBP", {"quality": 90}),
    ("webp-rgba", rgba, "WEBP", {"lossless": True}),
    ("bmp-dpi", base, "BMP", {"dpi": (150, 100)}),
    ("gif-palette", palette, "GIF", {}),
    ("gif-alpha", palette, "GIF", {"transparency": 13}),
]
exif_dpi = Image.Exif()
exif_dpi[274], exif_dpi[282], exif_dpi[283], exif_dpi[296] = 6, 300, 150, 2
page_cases.append(("jpeg-exif", base, "JPEG", {"exif": exif_dpi, "quality": 92}))
page_cases.append(("png-exif", base, "PNG", {"exif": exif_dpi}))
page_cases.append(("webp-exif", base, "WEBP", {"exif": exif_dpi, "lossless": True}))
manifest["page_cases"] = []
for name, image, format_name, options in page_cases:
    extension = {"JPEG": "jpg", "PNG": "png", "WEBP": "webp", "BMP": "bmp", "GIF": "gif"}[format_name]
    path = DEST / f"page-{name}.{extension}"
    image.save(path, format=format_name, **options)
    info = export_plan.image_page_info(path)
    shown = export_plan.load_display_image(path)
    kind, pixels, width, height = export_plan.pixels_item(shown)
    (DEST / f"page-{name}.pixels").write_bytes(pixels)
    rgb = shown.convert("RGB").tobytes()
    (DEST / f"page-{name}.rgb").write_bytes(rgb)
    manifest["page_cases"].append({
        "name": name, "extension": extension, "kind": kind,
        "width": width, "height": height,
        "orientation": info["orientation"],
        "stored_width": info["pixels"][0], "stored_height": info["pixels"][1],
        "page_width": info["size"][0], "page_height": info["size"][1],
        "jpeg": info["jpeg"],
        "files": {"image": hashlib.sha256(path.read_bytes()).hexdigest(),
                  "pixels": hashlib.sha256(pixels).hexdigest(),
                  "rgb": hashlib.sha256(rgb).hexdigest()},
    })
(DEST / "MANIFEST.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8", newline="\n")
print(f"generated {len(cases)} JPEG, {len(pipeline_cases)} pipeline, {len(decode_images)} decode, and {len(tiff_cases)} TIFF cases in {DEST}")
