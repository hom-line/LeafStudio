"""Export the worktree's Tk translation table and handwriting translation probes.

Run only with APPDATA, LOCALAPPDATA, TEMP and TMP isolated below tmp/.
"""

import json
import os
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]


def main(argv):
    """No arguments: writes app/Dsp.Core/HandwritingTranslations.json and tmp/e2_i18n.tsv (the extraction).
    --reference OUT_TSV (T215, every run): writes only OUT_TSV and says whether the catalogue in app/ is current."""
    check = len(argv) > 2 and argv[1] == "--reference"
    for key in ("APPDATA", "LOCALAPPDATA", "TEMP", "TMP"):
        value = os.environ.get(key, "")
        if not value or not Path(value).resolve().is_relative_to(ROOT / "tmp"):
            raise RuntimeError(key + " must be under this worktree's tmp")
    sys.path.insert(0, str(ROOT))
    import i18n
    from i18n_en import EN

    data_path = ROOT / "app" / "Dsp.Core" / "HandwritingTranslations.json"
    catalogue = json.dumps(list(EN.items()), ensure_ascii=False, separators=(",", ":"))
    if check:
        current = data_path.read_text(encoding="utf-8") == catalogue
    else:
        data_path.write_text(catalogue, encoding="utf-8", newline="\n")
        current = True

    strings = set(EN)
    corpus_path = ROOT / "tmp" / "e2_step1b" / "reference.json"
    corpus = json.loads(corpus_path.read_text(encoding="utf-8")) if corpus_path.is_file() else []

    def collect(value):
        if isinstance(value, dict):
            for key, item in value.items():
                if key in ("display", "note", "statusLine") and isinstance(item, str):
                    strings.add(item)
                collect(item)
        elif isinstance(value, list):
            for item in value:
                collect(item)

    collect(corpus)
    # Exercise every catalogue pattern with captured values that recognize can emit.
    token = i18n._TOKEN
    for key in EN:
        if token.search(key):
            for replacement in ("字", "手寫", "3.14"):
                strings.add(token.sub(lambda m: m.group(0)[0] if m.group(0) in ("%%", "{{", "}}")
                                      else replacement, key))
    # The recognition result combines these segments for candidate display and status.
    for source in ("作者模板", "合成模板", "我的筆跡", "模仿字形"):
        for score in ("0.00", "0.52", "1.00"):
            strings.add(" · " + source + " · 相似度 " + score)
    for status in ("辨識引擎沒有找到文字；可人工輸入（結果不是模型成功的證據）",
                   "候選歧義：「字」／「手寫」分數接近；請人工確認"):
        strings.add(status)

    output = [[value, i18n._translate(value)] for value in sorted(strings)]
    reference_path = Path(argv[2]).resolve() if check else ROOT / "tmp" / "e2_i18n.tsv"
    reference_path.parent.mkdir(parents=True, exist_ok=True)
    with reference_path.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("chinese_json\tenglish_json\n")
        for chinese, english in output:
            stream.write(json.dumps(chinese, ensure_ascii=False) + "\t" +
                         json.dumps(english, ensure_ascii=False) + "\n")
    print(json.dumps({"catalogue_entries": len(EN), "probes": len(output), "catalogue_current": current},
                     ensure_ascii=False))


if __name__ == "__main__":
    main(sys.argv)
