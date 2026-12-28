"""Isolated GlyphSense e2 reference and executed-function inventory.

Run with an isolated APPDATA/LOCALAPPDATA/TEMP/TMP and the worktree Python path.
No Tk window or user profile data is opened.
"""

import json
import os
from pathlib import Path
import random
import struct
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
BOARD = (760, 245)
DEFAULTS = dict(Mode="single", Scope="auto", Memory=True, V799=True,
                V7910=True, Gs01=True, Imitated=True, Steady=True, Guides=True)


def glyph(symbol, left=.40, seed=1, jitter=0.0, top=.12, size=.76):
    from glyphsense_v79 import GlyphFactory
    k = BOARD[1] / BOARD[0]
    return [[[round(left + x * size * k, 6), round(top + y * size, 6)]
             for x, y in stroke]
            for stroke in GlyphFactory.make(symbol, seed=seed, jitter=jitter)]


def word(text, left=.08, step=.21, seed=3):
    step = min(step, .85 / len(text))
    return [stroke for i, ch in enumerate(text)
            for stroke in glyph(ch, left + i * step, seed + i)]


def corpus():
    # The original T123 cases, expressed with the same GlyphFactory and geometry.
    cases = [
        ("seven", glyph("7"), {}),
        ("A-letters", glyph("A", seed=2), {"Scope": "letters"}),
        ("a-lower-no-guides", glyph("a", seed=4), {"Scope": "lowercase", "Guides": False}),
        ("five-digits-no-steady", glyph("5", seed=5, jitter=.02), {"Scope": "digits", "Steady": False}),
        ("five-wobble-steady", glyph("5", seed=5, jitter=.03), {"Scope": "digits"}),
        ("two-shaky-steady", glyph("2", seed=13, jitter=.08), {}),
        ("two-shaky-no-steady", glyph("2", seed=13, jitter=.08), {"Steady": False}),
        ("zhong-zh", glyph("中", seed=6), {"Scope": "zh-TW"}),
        ("lin-v799", glyph("林", seed=7), {"V7910": False}),
        ("three-v7910", glyph("3", seed=8), {"Gs01": False}),
        ("eight-v798", glyph("8", seed=9), {"V799": False}),
        ("B-bilingual-no-imitated", glyph("B", seed=10), {"Scope": "bilingual", "Imitated": False}),
        ("line-12", word("12"), {"Mode": "line"}),
        ("line-hanzi", word("你好"), {"Mode": "line", "Scope": "zh-TW"}),
        ("auto-two-groups", word("ab"), {"Mode": "auto"}),
        ("auto-one-group", glyph("9", seed=11), {"Mode": "auto"}),
        ("memory-off", glyph("7", seed=12), {"Memory": False}),
    ]
    bank = json.loads((ROOT / "glyphsense_data" / "author_templates_gs01.json").read_text(encoding="utf-8"))
    hanzi = list(dict.fromkeys(item["char"] for item in bank["items"]
                              if item["category"] == "hanzi"))[:50]
    for i, ch in enumerate("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz" + "".join(hanzi)):
        # Fixed jitter; both implementations will consume these same saved coordinates.
        item = next((it for it in bank["items"] if it["char"] == ch), None)
        if item is None:
            continue
        rng = random.Random(510000 + i)
        strokes = [[[max(0.0, min(1.0, round(.40 + (x + rng.uniform(-.002, .002)) * .76 * BOARD[1] / BOARD[0], 6))),
                     max(0.0, min(1.0, round(.12 + (y + rng.uniform(-.002, .002)) * .76, 6)))]
                    for x, y in s] for s in item["strokes"]]
        cases.append(("bank-" + str(i) + "-" + ch, strokes, {}))
    for mode in ("single", "line", "auto"):
        for scope in ("auto", "zh-TW", "bilingual", "digits", "letters", "uppercase", "lowercase"):
            cases.append(("grid-" + mode + "-" + scope, word("12") if mode != "single" else glyph("A"),
                          {"Mode": mode, "Scope": scope}))
    for name, options in (("gs01", {}), ("v7910", {"Gs01": False}),
                          ("v799", {"V7910": False}), ("v798", {"V799": False}),
                          ("steady-off", {"Steady": False}), ("guides-off", {"Guides": False}),
                          ("imitated-off", {"Imitated": False}), ("memory-off-extra", {"Memory": False})):
        cases.append(("switch-" + name, glyph("A", seed=30), options))
    for text in ("你好", "ab12", "中A5", "12345678"):
        cases.append(("word-" + text, word(text), {"Mode": "line"}))
    cases.append(("limit-strokes", [[[.5, .5]] for _ in range(256)], {}))
    cases.append(("limit-points", [[[i / 4999, .5] for i in range(5000)]], {}))
    cases.append(("bad-coordinate", [[[1.1, .5]]], {}))
    cases.append(("bad-mode", glyph("A"), {"Mode": "invalid"}))
    return cases


def run(out_dir, stable=False):
    """stable (E10 A): every author-bank shortlist is ordered with a stable sort (equal similarities: smaller index
    first, as C# does); tie-steps.json lists the steps where that changed a shortlist (numpy's own order differed)."""
    for key in ("APPDATA", "LOCALAPPDATA", "TEMP", "TMP"):
        value = os.environ.get(key, "")
        if not value or not Path(value).resolve().is_relative_to(ROOT / "tmp"):
            raise RuntimeError(key + " must be isolated under this worktree's tmp")
    out_dir.mkdir(parents=True, exist_ok=True)
    sys.path.insert(0, str(ROOT / "algo"))
    sys.path.insert(0, str(ROOT))
    from algo_ops import OpError
    import handwriting_ops as hw
    cases = corpus()
    tie_now = [False]
    tie_steps = []
    if stable:
        import glyphsense_authorbank_gs01 as authorbank
        import numpy

        class StableNumpy:
            def __getattr__(self, name):
                return getattr(numpy, name)

            @staticmethod
            def argsort(values):
                return numpy.argsort(values, kind="stable")

        original_shortlist = authorbank.AuthorBank.shortlist

        def stable_shortlist(self, strokes, *, allowed, k=None):
            unstable = original_shortlist(self, strokes, allowed=allowed, k=k)
            saved, authorbank._np = authorbank._np, StableNumpy()
            try:
                ordered = original_shortlist(self, strokes, allowed=allowed, k=k)
            finally:
                authorbank._np = saved
            if ordered != unstable:
                tie_now[0] = True
            return ordered

        authorbank.AuthorBank.shortlist = stable_shortlist
    (out_dir / "cases.json").write_text(json.dumps(cases, ensure_ascii=False), encoding="utf-8", newline="\n")
    # T217: the ink of the memory steps below, so that C# replays exactly the same requests
    (out_dir / "extra-ink.json").write_text(json.dumps({"z": glyph("Z", seed=41), "line": word("你好", seed=31)}),
                                            encoding="utf-8", newline="\n")
    calls = set()
    mod_names = ("glyphsense_", "handwriting_ops", "handwriting_core", "handwriting_engines", "i18n")
    root_prefix = str(ROOT) + os.sep

    def trace(frame, event, arg):
        if event == "call":
            code = frame.f_code
            filename = code.co_filename
            if filename.startswith(root_prefix):
                name = filename.rsplit(os.sep, 1)[-1]
                if name.startswith(mod_names):
                    calls.add((filename[len(root_prefix):].replace("\\", "/"),
                               code.co_name, code.co_firstlineno))
        return None

    output = []
    progress = out_dir / "progress.jsonl"
    def save(name, value, started):
        output.append((name, value))
        if tie_now[0]:
            tie_steps.append(name)
            tie_now[0] = False
        with progress.open("a", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps({"name": name, "seconds": time.perf_counter() - started,
                                     "value": value}, ensure_ascii=False) + "\n")

    sys.settrace(trace)
    try:
        started = time.perf_counter()
        save("warm", hw.memory_command(out_dir, {"Action": "warm"}), started)
        for name, strokes, options in cases:
            started = time.perf_counter()
            req = dict(DEFAULTS, **options)
            req.update(Strokes=strokes, Canvas=list(BOARD))
            try:
                value = hw.recognize(out_dir, req)
            except OpError as exc:
                value = {"code": exc.code}
            save(name, value, started)
        started = time.perf_counter()
        save("remember-glyph", hw.remember(out_dir, {"Kind": "glyph", "Text": "Z",
                                                       "Strokes": glyph("Z", seed=41)}), started)
        started = time.perf_counter()
        save("recognized-memory", hw.recognize(out_dir, dict(DEFAULTS, Strokes=glyph("Z", seed=41),
                                                              Canvas=list(BOARD))), started)
        started = time.perf_counter()
        save("imitated-add", hw.memory_command(out_dir, {"Action": "imitated-add", "Text": "你好"}), started)
        line_ink = word("你好", seed=31)
        started = time.perf_counter()
        line = hw.recognize(out_dir, dict(DEFAULTS, Strokes=line_ink, Canvas=list(BOARD), Mode="line", Scope="zh-TW"))
        save("line-before-learn", line, started)
        started = time.perf_counter()
        learned = hw.remember(out_dir, {"Kind": "phrase", "Text": "你好", "LineToken": line["lineToken"],
                                        "Strokes": line_ink, "Canvas": list(BOARD)})
        save("remember-line", learned, started)
        started = time.perf_counter()
        save("line-after-learn", hw.recognize(out_dir, dict(DEFAULTS, Strokes=line_ink,
                                                             Canvas=list(BOARD), Mode="line", Scope="zh-TW")), started)
    finally:
        sys.settrace(None)
        (out_dir / "executed-functions.tsv").write_text(
            "module\tfunction\tline\n" + "".join(f"{p}\t{f}\t{n}\n" for p, f, n in sorted(calls)),
            encoding="utf-8", newline="\n")
        (out_dir / "reference.json").write_text(json.dumps(output, ensure_ascii=False), encoding="utf-8", newline="\n")
        if stable:
            (out_dir / "tie-steps.json").write_text(json.dumps(tie_steps, ensure_ascii=False), encoding="utf-8", newline="\n")


def math_vectors(out_file):
    for key in ("APPDATA", "LOCALAPPDATA", "TEMP", "TMP"):
        value = os.environ.get(key, "")
        if not value or not Path(value).resolve().is_relative_to(ROOT / "tmp"):
            raise RuntimeError(key + " must be isolated under this worktree's tmp")
    import math
    names = ("sin", "cos", "atan2", "hypot", "sqrt", "exp", "log", "dist",
             "degrees", "radians", "ceil", "isfinite")
    original = {name: getattr(math, name) for name in names}
    seen = {name: 0 for name in names}
    rows = []

    def bits(value):
        return f"{struct.unpack('<Q', struct.pack('<d', float(value)))[0]:016x}"

    def add(name, args, result, source):
        if name == "dist":
            args = tuple(args[0]) + tuple(args[1])
        if len(args) > 4:
            return
        rows.append("\t".join((source, name, ",".join(bits(arg) for arg in args), bits(result))))

    for name, fn in original.items():
        def make_wrapper(function_name, function):
            def wrapper(*args):
                result = function(*args)
                if seen[function_name] < 1000:
                    add(function_name, args, result, "actual")
                    seen[function_name] += 1
                return result
            return wrapper
        setattr(math, name, make_wrapper(name, fn))
    sys.path.insert(0, str(ROOT / "algo"))
    sys.path.insert(0, str(ROOT))
    import handwriting_ops as hw
    try:
        hw.memory_command(ROOT / "tmp", {"Action": "warm"})
        for name, strokes, options in corpus()[:20]:
            req = dict(DEFAULTS, **options)
            req.update(Strokes=strokes, Canvas=list(BOARD))
            hw.recognize(ROOT / "tmp", req)
    finally:
        for name, fn in original.items():
            setattr(math, name, fn)
    rng = random.Random(510002)
    for _ in range(10000):
        x, y, z, w = (rng.uniform(-8, 8) for _ in range(4))
        inputs = {"sin": (x,), "cos": (x,), "atan2": (x, y), "hypot": (x, y),
                  "sqrt": (abs(x) + 1e-12,), "exp": (x,), "log": (abs(x) + 1e-12,),
                  "dist": ((x, y), (z, w)), "degrees": (x,), "radians": (x,),
                  "ceil": (x,), "isfinite": (x,)}
        for name, args in inputs.items():
            add(name, args, original[name](*args), "random")
    smallest = float.fromhex("0x0.0000000000001p-1022")
    minimum_normal = float.fromhex("0x1.0p-1022")
    largest = sys.float_info.max
    norm_edges = (
        (0.0, 0.0), (-0.0, -0.0), (smallest, 0.0),
        (smallest, smallest), (minimum_normal, smallest),
        (minimum_normal, minimum_normal), (1.0, smallest),
        (1.0, 1.0), (largest, smallest), (largest, largest),
        (largest / 2, largest / 2), (float("inf"), 1.0),
        (float("inf"), float("nan")), (float("nan"), 1.0),
        (float("nan"), float("nan")),
    )
    for x, y in norm_edges:
        add("hypot", (x, y), original["hypot"](x, y), "edge")
        add("dist", ((x, y), (0.0, 0.0)), original["dist"]((x, y), (0.0, 0.0)), "edge")
    for first, second in ((largest, -largest), (minimum_normal, -minimum_normal),
                          (smallest, -smallest), (float("inf"), float("inf"))):
        add("dist", ((first, first), (second, second)),
            original["dist"]((first, first), (second, second)), "edge")
    out_file.write_text("source\tfunction\targs_hex\tresult_hex\n" + "\n".join(rows) + "\n",
                        encoding="utf-8", newline="\n")
    print(json.dumps({"actual": seen, "random_per_function": 10000,
                      "rows": len(rows)}, ensure_ascii=False))


def norm_research(vector_file):
    import math
    from decimal import Decimal, localcontext

    def split(value):
        product = value * 134217729.0
        high = product - (product - value)
        return high, value - high

    def two_sum(left, right):
        total = left + right
        temporary = total - left
        return total, (left - (total - temporary)) + (right - temporary)

    def two_product(left, right):
        product = left * right
        left_high, left_low = split(left)
        right_high, right_low = split(right)
        error = ((left_high * right_high - product) + left_high * right_low
                 + left_low * right_high) + left_low * right_low
        return product, error

    def dd_add(left, right):
        high, error = two_sum(left[0], right[0])
        return two_sum(high, error + left[1] + right[1])

    def dd_compare(left, right):
        return (left[0] > right[0]) - (left[0] < right[0]) or (left[1] > right[1]) - (left[1] < right[1])

    def correctly_rounded(first, second):
        squared = dd_add(two_product(first, first), two_product(second, second))
        root = math.sqrt(first * first + second * second)
        if root == 0.0:
            return root
        compared = dd_compare(squared, two_product(root, root))
        if compared == 0:
            return root
        lower = root if compared > 0 else math.nextafter(root, -math.inf)
        upper = math.nextafter(root, math.inf) if compared > 0 else root
        gap = upper - lower
        midpoint_squared = dd_add(two_product(lower, lower), two_product(lower, gap))
        midpoint_squared = dd_add(midpoint_squared, two_product(gap / 2, gap / 2))
        position = dd_compare(squared, midpoint_squared)
        if position < 0:
            return lower
        if position > 0:
            return upper
        return lower if struct.unpack('<Q', struct.pack('<d', lower))[0] % 2 == 0 else upper

    def split_square(value):
        split = value * 134217729.0
        high = split - (split - value)
        low = value - high
        square = value * value
        error = ((high * high - square) + 2.0 * high * low) + low * low
        return square, error

    def candidates(first, second):
        largest = max(abs(first), abs(second))
        if largest == 0.0:
            return (0.0,) * 6
        x, y = first / largest, second / largest
        x2, xerror = split_square(x)
        y2, yerror = split_square(y)
        square_sum = x2 + y2
        z = square_sum - x2
        add_error = (x2 - (square_sum - z)) + (y2 - z)
        root = math.sqrt(square_sum)
        root_square, root_error = split_square(root)
        correction = ((square_sum - root_square) + add_error + xerror + yerror - root_error) / (2.0 * root)
        with localcontext() as context:
            context.prec = 100
            exact = float((Decimal.from_float(first) ** 2 + Decimal.from_float(second) ** 2).sqrt())
        return (largest * math.sqrt(x2 + y2),
                largest * math.sqrt(math.fsum((x2, y2, xerror, yerror))),
                largest * (root + correction),
                exact,
                math.sqrt(first * first + second * second),
                correctly_rounded(first, second))

    mismatch = [0] * 6
    first_mismatch = [None] * 6
    count = 0
    with vector_file.open(encoding="utf-8") as stream:
        next(stream)
        for row in stream:
            source, name, args_hex, expected_hex = row.rstrip("\n").split("\t")
            if name not in ("hypot", "dist"):
                continue
            args = [struct.unpack('<d', struct.pack('<Q', int(part, 16)))[0] for part in args_hex.split(',')]
            x, y = args if name == "hypot" else (args[0] - args[2], args[1] - args[3])
            for index, result in enumerate(candidates(x, y)):
                got = struct.unpack('<Q', struct.pack('<d', result))[0]
                if got != int(expected_hex, 16):
                    mismatch[index] += 1
                    if first_mismatch[index] is None:
                        first_mismatch[index] = (source, name, args_hex, expected_hex, f"{got:016x}")
            count += 1
    print(json.dumps({"count": count, "mismatch": mismatch, "first": first_mismatch}, ensure_ascii=False))


def random_vectors(out_file):
    seeds = (("int", "0"), ("int", "-1234567890123456789"),
             ("int", str(2**130 + 123456789)), ("str", "0|你|standard|"),
             ("str", "0|A|natural|123"))
    lengths = (1, 2, 31, 32, 33, 53, 64, 65, 127, 128)
    limits = (1, 2, 3, 7, 31, 32, 33, 2**32 + 3, 2**63 + 13, 2**100 + 17)
    bounds = ((-.06, .06), (.5, 1.5), (-12.0, 12.0), (.3, .7))
    normals = ((0.0, 1.0), (1.0, .3), (-2.0, 2.0))

    def bits(value):
        return f"{struct.unpack('<Q', struct.pack('<d', value))[0]:016x}"

    with out_file.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("seed_type\tseed\toperation\tindex\tparameter\texpected\n")
        for seed_type, seed_text in seeds:
            seed = int(seed_text) if seed_type == "int" else seed_text
            for operation in ("random", "uniform", "gauss", "getrandbits", "randbelow", "choice", "shuffle"):
                generator = random.Random(seed)
                if operation == "shuffle":
                    values = list(range(10000))
                    generator.shuffle(values)
                for index in range(10000):
                    parameter = "-"
                    if operation == "random":
                        expected = bits(generator.random())
                    elif operation == "uniform":
                        first, second = bounds[index % len(bounds)]
                        parameter = bits(first) + "," + bits(second)
                        expected = bits(generator.uniform(first, second))
                    elif operation == "gauss":
                        mean, deviation = normals[index % len(normals)]
                        parameter = bits(mean) + "," + bits(deviation)
                        expected = bits(generator.gauss(mean, deviation))
                    elif operation == "getrandbits":
                        parameter = str(lengths[index % len(lengths)])
                        expected = str(generator.getrandbits(int(parameter)))
                    elif operation == "randbelow":
                        parameter = str(limits[index % len(limits)])
                        expected = str(generator._randbelow(int(parameter)))
                    elif operation == "choice":
                        expected = str(generator.choice(range(97)))
                    else:
                        expected = str(values[index])
                    stream.write("\t".join((seed_type, seed_text, operation, str(index), parameter, expected)) + "\n")
    print(json.dumps({"seeds": len(seeds), "methods": 7, "values_per_method": 10000,
                      "rows": len(seeds) * 7 * 10000}))


def shortlist_vectors(out_dir):
    for key in ("APPDATA", "LOCALAPPDATA", "TEMP", "TMP"):
        value = os.environ.get(key, "")
        if not value or not Path(value).resolve().is_relative_to(ROOT / "tmp"):
            raise RuntimeError(key + " must be isolated under this worktree's tmp")
    sys.path.insert(0, str(ROOT / "algo"))
    sys.path.insert(0, str(ROOT))
    import numpy as np
    from glyphsense_authorbank_gs01 import MODE_CATEGORIES, _vector, shared_bank

    out_dir.mkdir(parents=True, exist_ok=True)
    banks = {"single": shared_bank(), "line": shared_bank(synthetic=0)}
    metadata = {}
    for key, bank in banks.items():
        matrix = bank._matrix()
        matrix.tofile(out_dir / ("matrix-" + key + ".f32"))
        metadata[key] = {"rows": int(matrix.shape[0]), "columns": int(matrix.shape[1]),
                         "k": bank.shortlist_k or 30, "max_per_char": bank.max_per_char,
                         "items": [[item["category"], item["char"], item.get("provenance", "")]
                                   for item in bank.items]}

    queries = []
    tie_total = 0
    with (out_dir / "vectors.f32").open("wb") as vector_stream, \
         (out_dir / "similarities.f32").open("wb") as similarity_stream:
        for name, strokes, options in corpus():
            if name == "bad-coordinate":
                continue
            bank_key = "line" if options.get("Mode") == "line" else "single"
            bank = banks[bank_key]
            allowed = MODE_CATEGORIES[options.get("Scope", "auto")]
            vector = np.asarray(_vector(strokes), dtype="float32")
            matrix = bank._matrix()
            similarities = matrix @ vector
            order = np.argsort(-similarities)
            ties = int(np.count_nonzero(similarities[order[1:]] == similarities[order[:-1]]))
            tie_total += ties
            expected = bank.shortlist(strokes, allowed=allowed)
            offset = similarity_stream.tell() // 4
            vector.tofile(vector_stream)
            similarities.tofile(similarity_stream)
            queries.append({"name": name, "bank": bank_key, "allowed": sorted(allowed),
                            "expected": expected, "offset": offset, "ties": ties})
    (out_dir / "metadata.json").write_text(json.dumps({"banks": metadata, "queries": queries}, ensure_ascii=False),
                                             encoding="utf-8", newline="\n")
    print(json.dumps({"queries": len(queries), "bank_rows": {k: v["rows"] for k, v in metadata.items()},
                      "equal_similarity_pairs": tie_total}, ensure_ascii=False))


def shortlist_ties(out_dir):
    import numpy as np
    metadata = json.loads((out_dir / "metadata.json").read_text(encoding="utf-8"))
    all_similarities = np.fromfile(out_dir / "similarities.f32", dtype="float32")
    summary = {"queries": 0, "with_ties": 0, "stable_full_order_differs": 0,
               "stable_shortlist_differs": 0, "first_shortlist_difference": None}
    for query in metadata["queries"]:
        bank = metadata["banks"][query["bank"]]
        start = query["offset"]
        similarities = all_similarities[start:start + bank["rows"]]
        numpy_order = np.argsort(-similarities).tolist()
        stable_order = sorted(range(bank["rows"]), key=lambda index: -float(similarities[index]))
        allowed = set(query["allowed"])
        per = {}
        selected = []
        for index in stable_order:
            category, character, provenance = bank["items"][index]
            if category not in allowed:
                continue
            if bank["max_per_char"] and provenance == "synthetic-from-author":
                if per.get(character, 0) >= bank["max_per_char"]:
                    continue
                per[character] = per.get(character, 0) + 1
            selected.append(index)
            if len(selected) >= bank["k"]:
                break
        summary["queries"] += 1
        summary["with_ties"] += query["ties"] > 0
        summary["stable_full_order_differs"] += stable_order != numpy_order
        if selected != query["expected"]:
            summary["stable_shortlist_differs"] += 1
            if summary["first_shortlist_difference"] is None:
                mismatch = next(i for i, (left, right) in enumerate(zip(selected, query["expected"])) if left != right)
                summary["first_shortlist_difference"] = {"name": query["name"], "position": mismatch,
                                                          "stable": selected[mismatch], "numpy": query["expected"][mismatch]}
    print(json.dumps(summary, ensure_ascii=False))


if __name__ == "__main__":
    if sys.argv[1] == "--math-vectors":
        math_vectors(Path(sys.argv[2]).resolve())
    elif sys.argv[1] == "--norm-research":
        norm_research(Path(sys.argv[2]).resolve())
    elif sys.argv[1] == "--random-vectors":
        random_vectors(Path(sys.argv[2]).resolve())
    elif sys.argv[1] == "--shortlist-vectors":
        shortlist_vectors(Path(sys.argv[2]).resolve())
    elif sys.argv[1] == "--shortlist-ties":
        shortlist_ties(Path(sys.argv[2]).resolve())
    elif sys.argv[1] == "--stable":
        run(Path(sys.argv[2]).resolve(), stable=True)
    else:
        run(Path(sys.argv[1]).resolve())
