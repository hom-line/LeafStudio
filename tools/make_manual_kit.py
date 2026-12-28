# -*- coding: utf-8 -*-
"""S5.0b: the manual-acceptance kit for the whole of Leaf (run by leaf_manual_test.bat).

    py -3.12 tools/make_manual_kit.py [--no-build] [--no-launch] [--out <folder>]

Makes evidence/MANUAL/<yyyyMMdd_HHmmss>/ (a new folder each time, nothing is overwritten; B1 A):

- env/          the isolated Leaf: APPDATA, LOCALAPPDATA, DSP_SHELL_DATA, DSP_NOTES_DATA, DS_REAL_APPDATA,
                TESTNOTES_TEST_PROFILE all point here.  PYTHONUSERBASE stays the real %APPDATA%\\Python (read only).
                Language and theme are NOT preset: Leaf's default "system" (B4).
- samples/      synthetic material only (B3 A) and SHA256.json
- notes/        216 synthetic notes (the notes centre's root)
- sync/         the folder that stands in for the cloud in 帳號與同步
- out/          save exports here
- CHECKLIST_zh_TW.md   one row per feature (S4.7 feature map + notes + account)
- start_again.bat      reopen Leaf on this same kit
- BEFORE.json, AFTER_CHECK.txt   real folders and samples before / after (written when Leaf closes)

Builds Release first (B2 A) unless --no-build.  --no-launch makes the kit only (used by tests/test_manual_kit.py).
S6.71 (I1, I4 A): --out is made a full path; start_again.bat runs --again <kit>, which checks the real folders
(Windows' own, whatever APPDATA / LOCALAPPDATA say) after Leaf closes and warns in big letters when they changed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import site
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'app'
EXE = APP / 'Shell.Desktop' / 'bin' / 'Release' / 'net10.0' / 'Leaf Studio.exe'
TESTS_EXE = APP / 'Shell.Tests' / 'bin' / 'Release' / 'net10.0' / 'DuplexScanPDF.Shell.Tests.exe'
NOTES = 216


# ------------------------------------------------------------------ helpers
def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def crlf(path: Path, text: str):
    path.write_bytes(text.replace('\r\n', '\n').replace('\n', '\r\n').encode('utf-8'))


def known_folder(guid: str) -> str:
    """S6.71 (I4 A): a Windows known folder as Windows has it, whatever APPDATA / LOCALAPPDATA say ('' elsewhere)."""
    if os.name != 'nt':
        return ''
    import ctypes
    import uuid
    p = ctypes.c_wchar_p()
    g = ctypes.create_string_buffer(uuid.UUID(guid).bytes_le, 16)
    if ctypes.windll.shell32.SHGetKnownFolderPath(g, 0, None, ctypes.byref(p)) != 0:
        return ''
    try:
        return p.value or ''
    finally:
        ctypes.windll.ole32.CoTaskMemFree(p)


ROAMING_ID, LOCAL_ID = '3EB685DB-65F9-4CF6-A03A-E3EF65729F3D', 'F1B32785-6FBA-4FCF-9D55-7B8E7F157091'


def real_folders() -> dict[str, Path]:
    """The user's real folders a manual run must never change (CLAUDE.md rule 3). S6.71 (I4 A): Windows' own folders,
    so that a check run inside a kit (start_again.bat sets APPDATA / LOCALAPPDATA) still looks at the real ones."""
    out = {}
    roaming = known_folder(ROAMING_ID) or os.environ.get('APPDATA', '')
    local = known_folder(LOCAL_ID) or os.environ.get('LOCALAPPDATA', '')
    if roaming:
        out['%APPDATA%\\DuplexScanPDF'] = Path(roaming) / 'DuplexScanPDF'
        out['%APPDATA%\\Leaf Studio'] = Path(roaming) / 'Leaf Studio'           # S6.20 (R9 A)
    if local:
        out['%LOCALAPPDATA%\\DuplexScanPDF'] = Path(local) / 'DuplexScanPDF'
        out['%LOCALAPPDATA%\\test_notes'] = Path(local) / 'test_notes'
        out['%LOCALAPPDATA%\\Leaf'] = Path(local) / 'Leaf'
        out['%LOCALAPPDATA%\\Leaf Studio'] = Path(local) / 'Leaf Studio'
    return out


def listing(root: Path) -> dict[str, list[int]]:
    out = {}
    if not root.is_dir():
        return out
    for dirpath, _, files in os.walk(root):
        for name in files:
            p = Path(dirpath) / name
            try:
                st = p.stat()
            except OSError:
                continue
            out[str(p.relative_to(root))] = [st.st_size, st.st_mtime_ns]
    return out


def dotnet() -> str:
    """dotnet by its full path when PATH is too long for cmd to search (S5.0b)."""
    import shutil
    found = shutil.which('dotnet')
    if found:
        return found
    default = Path(os.environ.get('ProgramFiles', r'C:\Program Files')) / 'dotnet' / 'dotnet.exe'
    return str(default) if default.is_file() else 'dotnet'


def build() -> bool:
    for proj in (APP / 'Shell.Desktop' / 'Shell.Desktop.csproj', APP / 'Shell.Tests' / 'Shell.Tests.csproj'):
        for cmd in ([dotnet(), 'restore', str(proj), '--locked-mode'],
                    [dotnet(), 'build', str(proj), '-c', 'Release', '-nologo', '-v', 'q', '--no-restore']):
            print('  dotnet ' + ' '.join(cmd[1:3]) + ' ...', flush=True)
            if subprocess.run(cmd, cwd=ROOT).returncode != 0:
                return False
    return True


# ------------------------------------------------------------------ samples (synthetic only, B3 A)
def font(size):
    from PIL import ImageFont
    for name in ('msjh.ttc', 'mingliu.ttc', 'arial.ttf'):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    return ImageFont.load_default()


def page_image(title: str, lines: list[str], size=(1240, 1754)):
    from PIL import Image, ImageDraw
    img = Image.new('RGB', size, 'white')
    d = ImageDraw.Draw(img)
    d.text((100, 100), title, fill='black', font=font(64))
    for i, line in enumerate(lines):
        d.text((100, 260 + i * 70), line, fill=(30, 30, 30), font=font(40))
    d.rectangle((90, 90, size[0] - 90, size[1] - 90), outline=(120, 120, 120), width=3)
    return img


def make_samples(folder: Path):
    import fitz
    from PIL import Image, ImageDraw, ImageFilter
    folder.mkdir(parents=True)
    scans = folder / 'scans'
    scans.mkdir()
    for n in range(1, 5):   # ① 雙面：正面 1,3,5,7 頁；反面 8,6,4,2 頁（反面倒著掃）
        page_image('正面 %d（第 %d 頁）' % (n, 2 * n - 1), ['雙面合集測試', 'Front side %d' % n]).save(scans / ('front_%d.png' % n))
        page_image('反面 %d（第 %d 頁）' % (n, 10 - 2 * n), ['雙面合集測試', 'Back side %d' % n]).save(scans / ('back_%d.png' % n))
    doc = fitz.open()
    for n in range(1, 9):
        p = doc.new_page(width=595, height=842)
        p.insert_text((72, 90), 'Leaf 人工驗收文件 第 %d 頁' % n, fontname='china-t', fontsize=20)
        body = ['這是一段要翻譯的中文段落，用來測試全文翻譯和雙語工作稿。',
                'This is an English paragraph for translation and review.',
                '公式範例：E = mc², a² + b² = c²。',
                '表格：項目 | 數量 | 價格；紙張 | 2 | 30']
        for i, line in enumerate(body):
            p.insert_text((72, 150 + i * 32), line, fontname='china-t', fontsize=12)
        p.insert_text((290, 810), '- %d -' % n, fontname='helv', fontsize=10)
    doc.save(str(folder / 'document_8pages.pdf'))
    doc.close()
    doc = fitz.open()
    p = doc.new_page(width=595, height=842)
    p.insert_text((72, 90), 'Leaf 表單測試', fontname='china-t', fontsize=20)
    for i, (label, kind) in enumerate((('Name', fitz.PDF_WIDGET_TYPE_TEXT), ('Email', fitz.PDF_WIDGET_TYPE_TEXT),
                                       ('Agree', fitz.PDF_WIDGET_TYPE_CHECKBOX))):
        p.insert_text((72, 160 + i * 50), label, fontname='helv', fontsize=12)
        w = fitz.Widget()
        w.field_name, w.field_type = label, kind
        w.rect = fitz.Rect(160, 145 + i * 50, 160 + (20 if kind == fitz.PDF_WIDGET_TYPE_CHECKBOX else 250), 165 + i * 50)
        p.add_widget(w)
    doc.save(str(folder / 'form.pdf'))
    doc.close()
    # ⑥：傾斜、偏暗、有陰影的「拍照頁」
    page = page_image('拍照頁', ['透視校正、光線模式、掃描增強', '框選移除：這一行可以框起來移除', 'Photo of a page'], (1000, 1400))
    canvas = Image.new('RGB', (1500, 1800), (90, 80, 70))
    tilted = page.rotate(7, expand=True, fillcolor=(90, 80, 70))
    canvas.paste(tilted, (180, 120))
    shade = Image.new('L', canvas.size, 0)
    ImageDraw.Draw(shade).ellipse((-400, 900, 1100, 2400), fill=110)
    canvas = Image.composite(Image.new('RGB', canvas.size, (20, 20, 20)), canvas, shade.filter(ImageFilter.GaussianBlur(80)))
    canvas = canvas.point(lambda v: int(v * 0.8))
    canvas.save(folder / 'photo_page.jpg', quality=90)
    # ⑥ 智慧去背：雜亂背景上的物件
    img = Image.new('RGB', (900, 900), (200, 210, 190))
    d = ImageDraw.Draw(img)
    for i in range(0, 900, 60):
        d.line((i, 0, 900 - i, 900), fill=(150 + i % 90, 120, 110), width=6)
    d.ellipse((300, 180, 600, 480), fill=(220, 60, 40), outline='black', width=6)
    d.rectangle((360, 470, 540, 760), fill=(40, 90, 200), outline='black', width=6)
    for k in range(12):
        a = k * math.pi / 6
        d.line((450, 330, 450 + 140 * math.cos(a), 330 + 140 * math.sin(a)), fill=(250, 220, 60), width=4)
    img.save(folder / 'background_object.png')
    hashes = {str(p.relative_to(folder)).replace('\\', '/'): sha(p) for p in sorted(folder.rglob('*')) if p.is_file()}
    (folder / 'SHA256.json').write_text(json.dumps(hashes, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
    return hashes


# ------------------------------------------------------------------ checklist
CHECKLIST = [
    ('1. 外殼和首頁', [
        ('第一次開啟', '出現首次使用說明，按同意後進首頁'),
        ('語言和主題', '預設跟隨系統；到設定切換中／英文、淺色／深色，畫面立刻換；再切回「跟隨系統」'),
        ('左側模式列', '①～⑥、筆記、設定都點得到，回首頁正常'),
        ('最近檔案', '開過 samples 裡的檔案後，首頁「最近」出現它們'),
        ('說明 → 開啟資料夾', '開的是 kit 的 env 資料夾，不是你真的資料夾'),
    ]),
    ('2. ① 合集轉 PDF、② 補缺與編輯', [
        ('① 雙面合集', '加入 samples\\scans 的 front_1～4 和 back_1～4，選反面倒序，輸出到 out\\；頁序是 1～8'),
        ('① 單張／批量模式', '兩種模式都能輸出'),
        ('① 頁首頁尾、浮水印', '輸出選項加上頁碼和浮水印，輸出的 PDF 看得到'),
        ('② 補缺頁', '開 document_8pages.pdf：選取、刪除、複製、另存選取頁、插入到目前頁後'),
    ]),
    ('3. ③ 內容編輯', [
        ('頁面', '旋轉 90°、水平／垂直鏡像，存檔後重開仍正確'),
        ('畫筆', '粗細、顏色、透明度、筆刷樣式、畫線方式、智慧直線吸附、輕壓感'),
        ('圖形', '新增圖形、改外觀和線條樣式、圖層順序、複製／刪除'),
        ('文字', '新增／覆寫文字、改字型、螢光標示'),
        ('PDF 工具：註解、審閱回覆', '加註解並回覆，存檔重開還在'),
        ('PDF 工具：填寫表單', '開 form.pdf，填 Name、Email、勾 Agree，另存到 out\\'),
        ('PDF 工具：改字', '改一行文字，另存'),
        ('PDF 工具：簽署、信任的根憑證', '沒有測試憑證可略過，填 NOT_RUN'),
        ('智慧筆跡', '筆畫分組、拆組／合併、轉成可編輯文字、手寫公式、筆跡校準'),
        ('辨識與修補', '框選／校準、局部 OCR、修改辨識文字、局部文字修補、替換辨識文字'),
        ('文件資訊', '看得到頁數、大小等資訊'),
        ('原檔保護', '關掉 Leaf 後 AFTER_CHECK.txt 顯示 samples 的雜湊沒變'),
    ]),
    ('4. ④ 全文翻譯、⑤ 報告／書寫', [
        ('④ 原文對照譯文', '開 document_8pages.pdf，翻第 1 頁；原文和譯文並排'),
        ('④ 雙語工作稿', '輸出雙語工作稿到 out\\'),
        ('⑤ 全螢幕講解', '進全螢幕、換頁、離開'),
        ('⑤ 暫時畫筆', '講解時畫線，離開後消失'),
    ]),
    ('5. ⑥ 修復調整', [
        ('掃描增強、透視校正、光線模式', '開 photo_page.jpg，校正成正的、變亮'),
        ('框選移除、文字提取', '框起一行文字移除；提取文字'),
        ('智慧去背', '開 background_object.png，背景去掉（需可用記憶體 ≥ 8 GB）'),
        ('PC 鏡頭、自動拍照', '有鏡頭才做；沒有填 NOT_RUN'),
    ]),
    ('6. 筆記中心', [
        ('開啟筆記', '看到 216 篇「測試筆記 001～216」'),
        ('搜尋', '搜「測試筆記 100」找得到'),
        ('[[連結]]', '在一篇筆記打 [[，出現清單，選一篇建立連結'),
        ('改名同步', '改一篇被連結的筆記名稱，連到它的筆記跟著改'),
        ('關係圖譜', '打開圖譜，能縮放、拖曳'),
        ('白板', '新增卡片和連線，存檔重開還在'),
        ('匯入 PDF', '匯入 document_8pages.pdf 成筆記'),
    ]),
    ('7. 設定、元件中心、歷史', [
        ('設定', '語言、主題、啟動畫面等改了會保存，重開 Leaf（start_again.bat）仍在'),
        ('元件中心', 'OCR、手寫設定看得到；D193 A：「自動分析」和 RapidOCR 是灰色'),
        ('OCR 語言（D194 A）', '在 ① 和 ③ 用得到 OCR 語言設定'),
        ('歷史紀錄', '首頁 → 歷史，列出剛才的操作'),
    ]),
    ('8. 帳號與同步', [
        ('資料夾同步', '同步位置選 kit 的 sync\\ 資料夾；同步後 sync\\ 裡有檔案'),
        ('Google 帳號', 'BLOCKED_DEPENDENCY：kit 不放 Google 用戶端、不連網（D198 A）'),
    ]),
    ('9. 你自己想試的（選填）', [
        ('自己的檔案', '手動拖進 Leaf 試，寫下檔案類型和結果（不要寫私人內容）'),
    ]),
]


def checklist(kit: Path) -> str:
    lines = ['# Leaf 人工驗收清單', '',
             '> 驗收資料夾：`%s`' % kit,
             '> 結果填 `PASS`／`FAIL`／`NOT_RUN`。有一行 FAIL 就整份 FAIL；有 NOT_RUN 但沒有 FAIL 就是 PARTIAL。',
             '> 素材都在 `samples\\`，輸出請存到 `out\\`。Leaf 關掉之後看 `AFTER_CHECK.txt`。', '']
    for title, rows in CHECKLIST:
        lines += ['## ' + title, '', '| 項目 | 怎麼做、預期看到什麼 | 結果 | 備註 |', '|---|---|---|---|']
        lines += ['| %s | %s |  |  |' % row for row in rows]
        lines.append('')
    lines += ['## 總結', '', '- 整份結果：', '- 驗收日期：', '']
    return '\n'.join(lines)


# ------------------------------------------------------------------ environment
def kit_env(kit: Path) -> dict[str, str]:
    env_dir = kit / 'env'
    roaming, local = env_dir / 'roaming', env_dir / 'local'
    for d in (roaming, local, env_dir / 'shell', env_dir / 'notesdata', env_dir / 'profile'):
        d.mkdir(parents=True, exist_ok=True)
    real = os.environ.get('APPDATA', '')
    env = dict(os.environ, APPDATA=str(roaming), LOCALAPPDATA=str(local), DSP_SHELL_DATA=str(env_dir / 'shell'),
               DSP_NOTES_DATA=str(env_dir / 'notesdata'), DS_REAL_APPDATA=str(roaming),
               TESTNOTES_TEST_PROFILE=str(env_dir / 'profile'), AVALONIA_TELEMETRY_OPTOUT='1',
               DOTNET_CLI_TELEMETRY_OPTOUT='1', PYTHONUTF8='1')
    env.pop('DSP_UI_LANGUAGE', None)                # B4: language follows the system
    env.pop('DSP_SHELL_SPLASH', None)
    if real:
        env['PYTHONUSERBASE'] = str(Path(real) / 'Python')
        # the algorithm service starts Python with -E (ignores PYTHONUSERBASE): point it at the real user packages
        try:
            real_site = Path(site.getusersitepackages())
            if real_site.is_dir() and Path(real) in real_site.parents:
                fake = roaming / real_site.relative_to(real)
                fake.mkdir(parents=True, exist_ok=True)
                (fake / 'real_user_site.pth').write_text(str(real_site) + '\n', encoding='utf-8')
        except (OSError, ValueError):
            pass
    return env


ENV_KEYS = ('APPDATA', 'LOCALAPPDATA', 'DSP_SHELL_DATA', 'DSP_NOTES_DATA', 'DS_REAL_APPDATA', 'TESTNOTES_TEST_PROFILE',
            'PYTHONUSERBASE', 'AVALONIA_TELEMETRY_OPTOUT')


def start_again_bat(kit: Path, env: dict[str, str]) -> str:
    """S6.71 (I4 A): reopens Leaf through this tool (--again), which checks the real folders after Leaf closes."""
    lines = ['@echo off', 'rem Reopen Leaf on this kit (isolated folders; your real data is not used).',
             'rem The window stays open while Leaf runs; the real folders are checked when Leaf closes.', 'setlocal',
             'set "DSP_UI_LANGUAGE="', 'set "DSP_SHELL_SPLASH="']
    lines += ['set "%s=%s"' % (k, env[k]) for k in ENV_KEYS if k in env]
    lines += ['py -3.12 "%s" --again "%s"' % (Path(__file__).resolve(), kit),
              'if errorlevel 1 pause', '']
    return '\n'.join(lines)


def bat_paths_full(text: str) -> list[str]:
    """S6.71 (I1 A): the folder settings of a start_again.bat that are not full paths (empty: all are)."""
    bad = []
    for line in text.splitlines():
        if line.startswith('set "') and '=' in line:
            key, value = line[5:].rstrip('"').split('=', 1)
            if key in ENV_KEYS and key != 'AVALONIA_TELEMETRY_OPTOUT' and value and not os.path.isabs(value):
                bad.append(key)
    return bad


# ------------------------------------------------------------------ after
def after_check(kit: Path, before: dict, hashes: dict) -> tuple[bool, str]:
    out, ok = [], True
    for label, folder in real_folders().items():
        now = listing(folder)
        changed = sorted(set(map(tuple, ((k, *v) for k, v in before[label].items()))) ^
                         set(map(tuple, ((k, *v) for k, v in now.items()))))
        names = sorted({c[0] for c in changed})
        ok &= not names
        out.append('%s  %s  %s' % ('PASS' if not names else 'FAIL', label,
                                   '沒有變動（%d 個檔案）' % len(now) if not names else '有變動：' + '、'.join(names[:10])))
    samples = kit / 'samples'
    bad = [rel for rel, h in hashes.items() if not (samples / rel).is_file() or sha(samples / rel) != h]
    ok &= not bad
    out.append('%s  samples 原檔  %s' % ('PASS' if not bad else 'FAIL',
                                        '%d 個檔案雜湊沒變' % len(hashes) if not bad else '被改了：' + '、'.join(bad)))
    out.append('自動檢查：%s（人工驗收結果看 CHECKLIST_zh_TW.md）' % ('PASS' if ok else 'FAIL'))
    return ok, '\n'.join(out) + '\n'


# ------------------------------------------------------------------ main
def make_kit(kit: Path) -> tuple[dict[str, str], dict, dict]:
    kit = Path(os.path.abspath(kit))                  # S6.71 (I1 A): a relative --out made relative paths (2026-12-21)
    kit.mkdir(parents=True)
    before = {label: listing(folder) for label, folder in real_folders().items()}
    (kit / 'BEFORE.json').write_text(json.dumps(before, ensure_ascii=False) + '\n', encoding='utf-8')
    hashes = make_samples(kit / 'samples')
    for d in ('sync', 'out'):
        (kit / d).mkdir()
    env = kit_env(kit)
    notes = kit / 'notes'
    if TESTS_EXE.is_file():
        made = subprocess.run([str(TESTS_EXE), '--make-notes', str(notes), '--count', str(NOTES)], env=env,
                              capture_output=True, timeout=300)
        if made.returncode != 0:
            raise RuntimeError('make-notes failed: ' + made.stderr.decode('utf-8', 'replace')[:300])
    else:
        notes.mkdir()
    (kit / 'env' / 'notesdata' / 'roots.json').write_text(json.dumps({'Version': 1, 'Roots': [str(notes)]}), encoding='utf-8')
    (kit / 'CHECKLIST_zh_TW.md').write_text(checklist(kit), encoding='utf-8')
    bat = start_again_bat(kit, env)
    if bat_paths_full(bat):
        raise RuntimeError('start_again.bat would have relative folders: ' + ', '.join(bat_paths_full(bat)))
    crlf(kit / 'start_again.bat', bat)
    return env, before, hashes


def alert(text: str):
    """S6.71 (I4 A): a real folder changed: say it in big letters, and in a message box on Windows."""
    banner = '!' * 60
    print('\n'.join(['', banner, '  注意：你真的資料夾有變動！ / WARNING: your real folders changed!', banner, text]), flush=True)
    if os.name == 'nt':
        try:
            import ctypes
            ctypes.windll.user32.MessageBoxW(None, '注意：你真的資料夾有變動！\nWARNING: your real folders changed!\n\n' + text,
                                             'Leaf Studio 驗收', 0x30)
        except OSError:
            pass


def again(kit: Path) -> int:
    """S6.71 (I4 A): start_again.bat's run: the real folders before, Leaf on the kit's variables, the check after
    (in a new AFTER_CHECK_<time>.txt; the first one is kept)."""
    kit = Path(os.path.abspath(kit))
    hashes_file = kit / 'samples' / 'SHA256.json'
    hashes = json.loads(hashes_file.read_text(encoding='utf-8')) if hashes_file.is_file() else {}
    bad = [k for k in ('APPDATA', 'LOCALAPPDATA', 'DSP_SHELL_DATA', 'DSP_NOTES_DATA') if not os.path.isabs(os.environ.get(k, ''))]
    if bad:
        print('這些路徑不是完整路徑，不開 Leaf：' + '、'.join(bad))
        return 2
    before = {label: listing(folder) for label, folder in real_folders().items()}
    stamp = time.strftime('%Y%m%d_%H%M%S')
    print('Leaf 開啟中。關掉 Leaf 後會比對你真的資料夾。', flush=True)
    subprocess.run([str(EXE)], cwd=kit)
    ok, text = after_check(kit, before, hashes)
    (kit / ('AFTER_CHECK_%s.txt' % stamp)).write_text(text, encoding='utf-8')
    print(text, flush=True)
    if not ok:
        alert(text)
        return 2
    return 0


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument('--no-build', action='store_true')
    ap.add_argument('--no-launch', action='store_true')
    ap.add_argument('--out', type=Path)
    ap.add_argument('--again', type=Path, help='start_again.bat: open Leaf on this kit and check the real folders after')
    a = ap.parse_args(argv)
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding='utf-8', errors='replace')
        except (AttributeError, ValueError):
            pass
    if a.again:
        return again(a.again)
    if not a.no_build:
        print('建置 Release ...', flush=True)
        if not build():
            print('建置失敗，請看上面的訊息。')
            return 1
    if not a.no_launch and not EXE.is_file():
        print('找不到 %s，請先建置。' % EXE)
        return 1
    kit = a.out or ROOT / 'evidence' / 'MANUAL' / time.strftime('%Y%m%d_%H%M%S')
    env, before, hashes = make_kit(kit)
    kit = Path(os.path.abspath(kit))
    print('驗收資料夾：%s' % kit)
    print('清單：%s' % (kit / 'CHECKLIST_zh_TW.md'))
    if a.no_launch:
        return 0
    if os.name == 'nt':
        try:
            os.startfile(kit / 'CHECKLIST_zh_TW.md')   # the checklist opens beside Leaf
        except OSError:
            print('（沒有能開 .md 的程式，請自己打開清單）')
    print('Leaf 開啟中。照清單操作；關掉 Leaf 後會做自動檢查。', flush=True)
    subprocess.run([str(EXE)], env=env, cwd=kit)
    ok, text = after_check(kit, before, hashes)
    (kit / 'AFTER_CHECK.txt').write_text(text, encoding='utf-8')
    print(text)
    if not ok:
        alert(text)
    print('要再開同一份驗收環境：%s' % (kit / 'start_again.bat'))
    return 0 if ok else 2


if __name__ == '__main__':
    raise SystemExit(main())
