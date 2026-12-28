"""S6.58 (L2 A): zh-CN interface texts from the zh-TW ones: a character map for the characters Leaf Studio uses,
then Taiwan wording to mainland wording, then 「」 to “”. Written by Claude; machine translation nobody has checked.

    py -3.12 tools/s658_zh_cn.py <texts.json from tools/s658_export_texts> app/Dsp.Core/Languages/zh-CN.json

A key with no Chinese (English-only counted forms) is left out: zh-CN reads the one-form key, as zh-TW does.
"""
import json
import re
import sys
# Traditional (Taiwan) -> Simplified for the characters used in Leaf Studio's interface texts.
PAIRS = """
陰阴 陽阳 個个 筆笔 這这 檔档 沒没 記记 資资 頁页 選选 會会 夾夹 寫写 匯汇 開开 讀读 動动 專专 來来 圖图 對对 無无 錄录 後后 設设 內内 連连 裡里 啟启 過过 還还 跡迹 結结 時时 刪删 儲储 確确 關关 經经 標标 輸输 單单 點点 數数 證证 區区 複复 與与 畫画 變变 認认 機机 語语 敗败 製制 務务 擇择 譯译 網网 試试 電电 腦脑 並并 從从 覽览 執执 組组 題题 進进 稱称 編编 閉闭 載载 輯辑 復复 檢检 話话 顯显 許许 間间 為为 補补 換换 測测 層层 統统 給给 處处 驗验 權权 嗎吗 庫库 舊旧 樣样 碼码 縮缩 繼继 憶忆 雲云 現现 訊讯 簽签 註注 憑凭 問问 離离 張张 暫暂 體体 長长 號号 說说 準准 著着 錯错 誤误 塊块 項项 轉转 詞词 掃扫 頭头 決决 紀纪 條条 狀状 歷历 擷撷 備备 兩两 態态 圍围 裝装 東东 傳传 節节 發发 書书 將将 邊边 鏡镜 帳帐 貼贴 範范 併并 調调 徑径 強强 較较 絕绝 隱隐 麼么 蓋盖 讓让 銷销 細细 計计 審审 錨锚 應应 圓圆 壓压 報报 幾几 視视 藍蓝 僅仅 鍵键 類类 閱阅 鑰钥 輪轮 釘钉 籤签 係系 戶户 級级 須须 斷断 實实 參参 則则 產产 螢萤 饋馈 側侧 終终 風风 紅红 損损 響响 剛刚 據据 紙纸 講讲 滿满 馬马 鈕钮 鐘钟 當当 詳详 業业 緒绪 聽听 麥麦 棄弃 達达 總总 遺遗 偵侦 壞坏 環环 隨随 雙双 純纯 觀观 軌轨 橢椭 構构 獨独 屬属 賽赛 種种 齊齐 滾滚 軸轴 攜携 綠绿 規规 約约 詢询 議议 驟骤 遠远 質质 訂订 釋释 淺浅 聲声 綴缀 黃黄 繪绘 顏颜 雜杂 診诊 篩筛 誰谁 擁拥 帶带 階阶 異异 幫帮 萬万 殼壳 辦办 際际 夠够 們们 溫温 懲惩 罰罚 輕轻 毀毁 協协 紋纹 學学 捨舍 疊叠 鉛铅 謝谢 虛虚 寬宽 負负 術术 該该 葉叶 廢废 摺折 綜综 歡欢 適适 靈灵 創创 齒齿 護护 穩稳 樂乐 週周 導导 義义 訪访 腳脚 攤摊 蹤踪 員员 嘗尝 擋挡 閒闲 贊赞 億亿 歸归 餘余 牆墙 衝冲 擊击 陣阵 橫横 納纳 邏逻 鋼钢 鎖锁 佈布 躍跃 灣湾 瀏浏 採采 於于 順顺 簡简 見见 尋寻 線线 預预 欄栏 續续 別别 湊凑 薦荐 習习 乾干 淨净 頂顶 擬拟 韓韩 佇伫 責责 捲卷 臺台 盤盘 誌志 隻只 鬆松 髮发 臉脸 滙汇 啟启 請请 識识"""
PAIRS += " 潤润 鏈链 費费 釣钓 魚鱼 覺觉 訴诉 軟软 擠挤 優优 橋桥 運运 歐欧"   # S6.59 (agy659 #3): characters of the small tables
CHARS = dict(p for p in (x.split() and (x[0], x[1]) for x in PAIRS.split()) if p[0] != p[1])

# Taiwan wording -> mainland wording, applied after the characters are simplified (longest first).
PHRASES = [
    ("文件", "\x00DOC\x00"),            # Taiwan 文件 (document) -> 文档, before anything makes a mainland 文件
    ("候选填入", "\x00CAND\x00"),        # agy #5: 候选 + 填入, not 选填
    ("储存格", "单元格"), ("回覆", "回复"), ("定位字元", "制表符"), ("栏位", "字段"), ("栏名", "列名"),
    ("建置", "构建"), ("侦测", "检测"), ("撷取", "提取"), ("去背", "抠图"), ("终端机", "终端"), ("连线", "连接"),
    ("壳层", "Shell"), ("相容", "兼容"), ("协定", "协议"), ("金钥", "密钥"), ("简报", "演示文稿"), ("活页簿", "工作簿"),
    ("背景服务", "后台服务"), ("唯读", "只读"), ("浮水印", "水印"), ("置中", "居中"), ("页首", "页眉"), ("页尾", "页脚"), ("存取被拒", "拒绝访问"),
    ("存取", "访问"), ("贴上", "粘贴"), ("原子笔", "圆珠笔"), ("萤光笔", "荧光笔"), ("萤光", "荧光"),
    ("档案总管", "文件资源管理器"), ("资源回收筒", "回收站"),
    ("子资料夹", "子文件夹"), ("资料夹", "文件夹"), ("资料库", "数据库"),
    ("档案", "文件"), ("档名", "文件名"), ("文字档", "文本文件"), ("纯文字", "纯文本"),
    ("程式码", "代码"), ("原始码", "源代码"), ("程式", "程序"),
    ("预设值", "默认值"), ("预设", "默认"), ("自订", "自定义"), ("设定", "设置"),
    ("网路", "网络"), ("介面", "界面"), ("视窗", "窗口"), ("列印", "打印"), ("影像", "图像"),
    ("资讯", "信息"), ("讯息", "消息"), ("支援", "支持"), ("搜寻", "搜索"), ("储存", "保存"),
    ("下拉选单", "下拉菜单"), ("选单", "菜单"), ("剪贴簿", "剪贴板"), ("专案", "项目"), ("品质", "质量"),
    ("硬碟", "硬盘"), ("磁碟", "磁盘"), ("记忆体", "内存"), ("伺服器", "服务器"), ("连结", "链接"),
    ("字型", "字体"), ("物件", "对象"), ("解析度", "分辨率"), ("萤幕", "屏幕"), ("滑鼠", "鼠标"),
    ("登入", "登录"), ("帐号", "账号"), ("帐户", "账户"), ("复原", "撤销"), ("软体", "软件"),
    ("硬体", "硬件"), ("范本", "模板"), ("汇入", "导入"), ("汇出", "导出"), ("回馈", "反馈"),
    ("外挂", "插件"), ("快取", "缓存"), ("数位", "数字"), ("签章", "签名"), ("页签", "标签页"),
    ("捷径", "快捷方式"), ("工作列", "任务栏"), ("核取方块", "复选框"), ("核取", "勾选"),
    ("视讯", "视频"), ("音讯", "音频"), ("影片", "视频"), ("辨识", "识别"), ("演算法", "算法"),
    ("最佳化", "优化"), ("讯号", "信号"), ("字元", "字符"), ("线上", "在线"), ("游标", "光标"),
    ("滑桿", "滑块"), ("滑杆", "滑块"), ("位元", "位"), ("执行绪", "线程"), ("预览", "预览"),
    ("存档", "保存"), ("档", "文件"), ("重新整理", "刷新"), ("内建", "内置"), ("覆写", "覆盖"), ("选填", "可选"),
    ("元件", "组件"), ("变数", "变量"), ("解除群组", "取消组合"), ("项目群组", "项目组"), ("群组", "分组"),
    ("\x00DOC\x00", "文档"), ("\x00CAND\x00", "候选填入"),
]

# agy #5: Leaf Chat's 預設 is a preset (预设), elsewhere a default (默认)
PRESET_KEYS = ("chat.v10.preset.", "chat.home.preset", "chat.backup.", "chat.v10.set.temp.preset", "chat.v10.help.4")
# agy #5: Taiwan 列 is a row and 欄 a column; mainland 行 and 列
TABLE_KEYS = ("projects.note.table.", "projects.import.note.")
KEEP_KEYS = ("translate.lang.",)   # language names written in their own language (日本語, 한국어)
ROW = re.compile(r"列(?![出为表])")
PUNCT = {"「": "“", "」": "”", "『": "‘", "』": "’"}

def convert(t: str, key: str = "") -> str:
    if key.startswith(KEEP_KEYS):
        return t
    if "日本語" in t:   # S6.59 (agy659 #3): Japanese written in Japanese, in the OCR language menu
        return convert(t.replace("日本語", "\x00JA\x00"), key).replace("\x00JA\x00", "日本語")
    t = "".join(CHARS.get(c, c) for c in t)
    if key.startswith(TABLE_KEYS):
        t = ROW.sub("\x00ROW\x00", t).replace("栏", "列").replace("\x00ROW\x00", "行")
    preset = key.startswith(PRESET_KEYS)
    for a, b in PHRASES:
        if preset and a in ("预设值", "预设"):
            continue
        t = t.replace(a, b)
    return "".join(PUNCT.get(c, c) for c in t)


def main() -> int:
    src, dst = sys.argv[1], sys.argv[2]
    data = json.load(open(src, encoding="utf-8"))
    out = {"_meta": {"language": "zh-CN", "machine": True, "note": "機器翻譯，未經人工校對"}}
    for section, texts in data.items():
        out[section] = {}
        for key, t in sorted(texts.items()):
            if t["zh"] is not None:
                out[section][key] = convert(t["zh"], key)
            elif t["en"] is not None and not t["en"].strip():
                out[section][key] = t["en"]
    with open(dst, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
        f.write("\n")
    print(dst, {k: len(v) for k, v in out.items() if k != "_meta"})
    return 0


if __name__ == "__main__":
    sys.exit(main())
