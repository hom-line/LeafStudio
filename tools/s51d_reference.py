"""Fresh Pillow/numpy background-removal answers from this worktree's Python stack."""
import json
import ctypes
import sys
from pathlib import Path

import numpy as np
import onnxruntime as ort
from PIL import Image


def cases():
    return [
        ("tiny", 7, 5),
        ("wide", 8000, 40),
        ("gradient", 640, 480),
        ("square", 1024, 1024),
        ("transparent", 13, 17),
    ]


def rgba_pattern(width, height, transparent):
    y, x = np.indices((height, width), dtype=np.int32)
    rgba = np.empty((height, width, 4), dtype=np.uint8)
    rgba[:, :, 0] = (x * 17 + y * 31) % 256
    rgba[:, :, 1] = (x * 7 + y * 53 + 41) % 256
    rgba[:, :, 2] = (x * 29 + y * 3 + 87) % 256
    rgba[:, :, 3] = ((x * 43 + y * 11) % 256) if transparent else 255
    return rgba


def require_memory():
    class Status(ctypes.Structure):
        _fields_ = [("length", ctypes.c_uint32), ("load", ctypes.c_uint32),
                    ("total_physical", ctypes.c_uint64), ("available_physical", ctypes.c_uint64),
                    ("total_page", ctypes.c_uint64), ("available_page", ctypes.c_uint64),
                    ("total_virtual", ctypes.c_uint64), ("available_virtual", ctypes.c_uint64),
                    ("available_extended", ctypes.c_uint64)]
    memory = Status()
    memory.length = ctypes.sizeof(memory)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(memory)):
        raise RuntimeError("GlobalMemoryStatusEx failed")
    print("available_physical_bytes", memory.available_physical, flush=True)
    if memory.available_physical < 8 * 1024**3:
        raise RuntimeError("BG_MEMORY_LOW")


def main():
    if len(sys.argv) == 6 and sys.argv[1] == "--infer-case":
        folder = Path(sys.argv[2])
        name, width, height = sys.argv[3], int(sys.argv[4]), int(sys.argv[5])
        source = Image.frombytes("RGBA", (width, height), (folder / f"{name}.rgba").read_bytes())
        rgb = source.convert("RGB").resize((1024, 1024), Image.Resampling.BILINEAR)
        (folder / f"{name}.rgb1024").write_bytes(rgb.tobytes())
        pixels = np.asarray(rgb, dtype=np.float32) / 255
        pixels -= np.array([.485, .456, .406], dtype=np.float32)
        pixels /= np.array([.229, .224, .225], dtype=np.float32)
        tensor = np.ascontiguousarray(pixels.transpose(2, 0, 1)[None])
        (folder / f"{name}.tensor").write_bytes(tensor.tobytes())
        require_memory()
        repo = Path(__file__).resolve().parents[1]
        sys.path.insert(0, str(repo / "algo"))
        from bg_ops import _physical_cores, _resize_mask
        options = ort.SessionOptions()
        options.intra_op_num_threads = min(8, _physical_cores())
        options.enable_cpu_mem_arena = False
        model = repo / "models" / "bg" / "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx"
        session = ort.InferenceSession(str(model), sess_options=options, providers=["CPUExecutionProvider"])
        output, = session.run(["output_image"], {"input_image": tensor})
        (folder / f"{name}.model").write_bytes(output.tobytes())
        (folder / f"{name}.mask").write_bytes(_resize_mask(output, (width, height)).tobytes())
        print("inferred", name, output.shape, flush=True)
        return
    folder = Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    manifest = []
    for name, width, height in cases():
        source = rgba_pattern(width, height, name == "transparent")
        (folder / f"{name}.rgba").write_bytes(source.tobytes())
        rgb = Image.fromarray(source, "RGBA").convert("RGB").resize((1024, 1024), Image.Resampling.BILINEAR)
        (folder / f"{name}.rgb1024").write_bytes(rgb.tobytes())
        pixels = np.asarray(rgb, dtype=np.float32) / 255
        pixels -= np.array([.485, .456, .406], dtype=np.float32)
        pixels /= np.array([.229, .224, .225], dtype=np.float32)
        tensor = np.ascontiguousarray(pixels.transpose(2, 0, 1)[None])
        (folder / f"{name}.tensor").write_bytes(tensor.tobytes())
        if "--infer-one" in sys.argv and name == "tiny":
            require_memory()
            repo = Path(__file__).resolve().parents[1]
            sys.path.insert(0, str(repo / "algo"))
            from bg_ops import _physical_cores
            options = ort.SessionOptions()
            options.intra_op_num_threads = min(8, _physical_cores())
            options.enable_cpu_mem_arena = False
            model = repo / "models" / "bg" / "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx"
            session = ort.InferenceSession(str(model), sess_options=options, providers=["CPUExecutionProvider"])
            output, = session.run(["output_image"], {"input_image": tensor})
            (folder / f"{name}.model").write_bytes(output.tobytes())
            from bg_ops import _resize_mask
            (folder / f"{name}.mask").write_bytes(_resize_mask(output, (width, height)).tobytes())
            print("inferred", name, output.shape, flush=True)
        manifest.append(dict(name=name, width=width, height=height))
    (folder / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")


if __name__ == "__main__":
    main()
