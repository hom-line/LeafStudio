using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>One glyph of the Leaf icon family: id, Chinese and English names (tooltip and accessible name, never
/// empty), and its outline in a 24 x 24 design box, drawn as strokes only.</summary>
public sealed record LeafGlyph(string Id, string Zh, string En, string Path, bool Nav);

/// <summary>S4.10 R0 spec 1.5: the icon family, drawn by code in the flow style chosen for the pen icons (D96):
/// round ends and joins, smooth curves, one stroke width, transparent background, colour from the theme. Seven
/// navigation glyphs (after agy's flow-nav.svg, redrawn on the 24 grid) and sixteen common actions; R2 adds ten for
/// ③'s icon toolbar and action rail; R3 three for ①; R4 ten for ② and ⑥.</summary>
public static class LeafGlyphs
{
    public const double Design = 24;

    public static readonly IReadOnlyList<LeafGlyph> All =
    [
        new("home", "首頁", "Home", "M4,11 L12,4.5 L20,11 M6.5,9.5 V19 Q6.5,20 7.5,20 H16.5 Q17.5,20 17.5,19 V9.5 M10,20 V15.5 Q10,14.5 11,14.5 H13 Q14,14.5 14,15.5 V20", true),
        new("collection", "① 合集轉 PDF", "① Collect to PDF", "M9,3.5 H15.5 L19.5,7.5 V17 Q19.5,18 18.5,18 H9 Q8,18 8,17 V4.5 Q8,3.5 9,3.5 Z M15.5,3.5 V7.5 H19.5 M5,7 V19.5 Q5,20.5 6,20.5 H15", true),
        new("repair", "② 補頁和修改", "② Fill gaps and edit", "M5,19 L14,10 M14,10 L16.5,7.5 Q17.5,6.5 18.5,7.5 Q19.5,8.5 18.5,9.5 L16,12 M11,4 V6.5 M5.5,9.5 H8 M7.2,5.7 L8.8,7.3", true),
        new("edit", "③ 內容編輯", "③ Edit content", "M4,19 C10,19 8,6 20,6", true),
        new("restore", "⑥ 修復調整", "⑥ Restore", "M4,9 V5.5 Q4,4 5.5,4 H9 M15,4 H18.5 Q20,4 20,5.5 V9 M20,15 V18.5 Q20,20 18.5,20 H15 M9,20 H5.5 Q4,20 4,18.5 V15 M8.5,9 L15.5,8 L16,15.5 L8,15 Z", true),
        new("notes", "筆記中心", "Notes", "M7,3.5 H17.5 Q19,3.5 19,5 V19 Q19,20.5 17.5,20.5 H7 Q5.5,20.5 5.5,19 V5 Q5.5,3.5 7,3.5 Z M9,3.5 V20.5 M12,9 H16 M12,12.5 H16", true),
        new("settings", "設定", "Settings", "M4,7 H11 M15,7 H20 M13,4.5 V9.5 M4,17 H7 M11,17 H20 M9,14.5 V19.5", true),
        // S4.10 R1: the two placeholder modes in the navigation bar (not counted as the seven navigation glyphs of R0)
        new("translate", "④ 翻譯", "④ Translate", "M4,5.5 H12 M8,5.5 V3.8 M5.5,5.5 Q6.5,10 11,12.5 M10.5,5.5 Q9.5,10 5,12.5 M12.5,20 L16,11 L19.5,20 M13.7,17 H18.3", false),
        new("report", "⑤ 報告", "⑤ Report", "M7,4.5 H17 Q18.5,4.5 18.5,6 V19 Q18.5,20.5 17,20.5 H7 Q5.5,20.5 5.5,19 V6 Q5.5,4.5 7,4.5 Z M9,17 V13.5 M12,17 V10 M15,17 V12", false),
        // S6.26 (U1 A): 工作區 in the navigation bar (not counted as the seven navigation glyphs of R0): two folders
        new("workspace", "工作區", "Workspace", "M3.5,9.5 Q3.5,8 5,8 H8.5 L10,9.7 H15.5 Q17,9.7 17,11.2 V17.5 Q17,19 15.5,19 H5 Q3.5,19 3.5,17.5 Z M7,5 H11.5 L13,6.7 H19 Q20.5,6.7 20.5,8.2 V15", false),
        // S6.61: 工作台 in the navigation bar (not counted as the seven navigation glyphs of R0): angle brackets in a window
        new("workbench", "工作台", "Workbench", "M5,4.5 H19 Q20.5,4.5 20.5,6 V18 Q20.5,19.5 19,19.5 H5 Q3.5,19.5 3.5,18 V6 Q3.5,4.5 5,4.5 Z M9,9 L6.3,12 L9,15 M15,9 L17.7,12 L15,15 M13,8 L11,16", false),
        // S6.82c (F1 A): the AI task manager's button beside 設定 (not a page): a window with a heartbeat
        new("ai-programs", "AI 工作管理員", "AI task manager", "M5,4.5 H19 Q20.5,4.5 20.5,6 V18 Q20.5,19.5 19,19.5 H5 Q3.5,19.5 3.5,18 V6 Q3.5,4.5 5,4.5 Z M6.5,12.5 H9 L10.7,8.5 L13.3,16 L15,12.5 H17.5", false),
        // S6.9: 專案 in the navigation bar (not counted as the seven navigation glyphs of R0): a folder with a small tree
        new("projects", "專案", "Projects", "M4,7 Q4,5.5 5.5,5.5 H9.5 L11,7.2 H18.5 Q20,7.2 20,8.7 V17.5 Q20,19 18.5,19 H5.5 Q4,19 4,17.5 Z M8.5,10.5 V15.5 H12.5 M8.5,13 H12.5", false),
        // S6.21 (E1 A): 檔案總管 in the navigation bar (not counted as the seven navigation glyphs of R0): a window with
        // its left pane and rows of files
        new("explorer", "檔案總管", "File Explorer", "M5,4.5 H19 Q20.5,4.5 20.5,6 V18 Q20.5,19.5 19,19.5 H5 Q3.5,19.5 3.5,18 V6 Q3.5,4.5 5,4.5 Z M9,4.5 V19.5 M12,9 H17.5 M12,12 H17.5 M12,15 H15.5", false),
        // S4.13a (D169 A): 歷史 and 說明 in the navigation bar (not counted as the seven navigation glyphs of R0)
        new("history", "歷史", "History", "M4,6 H14 M4,10.5 H11 M4,15 H9 M16,10.5 A4.5,4.5 0 1 1 16,19.5 A4.5,4.5 0 1 1 16,10.5 Z M16,12.8 V15 L17.6,16", false),
        new("help", "說明", "Help", "M12,3.5 A8.5,8.5 0 1 1 12,20.5 A8.5,8.5 0 1 1 12,3.5 Z M9.6,9.6 Q9.6,7.5 12,7.5 Q14.4,7.5 14.4,9.6 Q14.4,11.2 12,12.2 V13.6 M12,16.6 L12.01,16.6", false),
        new("open", "開啟", "Open", "M3.5,7 Q3.5,5.5 5,5.5 H9.5 L11.5,7.5 H19 Q20.5,7.5 20.5,9 V17.5 Q20.5,19 19,19 H5 Q3.5,19 3.5,17.5 Z", false),
        new("save", "儲存", "Save", "M12,4 V14 M8,10.5 L12,14.5 L16,10.5 M4.5,15.5 V18.5 Q4.5,20 6,20 H18 Q19.5,20 19.5,18.5 V15.5", false),
        new("export", "輸出", "Export", "M12,15 V4.5 M8,8.5 L12,4.5 L16,8.5 M4.5,13.5 V18.5 Q4.5,20 6,20 H18 Q19.5,20 19.5,18.5 V13.5", false),
        new("undo", "復原", "Undo", "M9,6 L5,10 L9,14 M5,10 H14 Q19,10 19,14.5 Q19,19 14,19 H11", false),
        new("redo", "重做", "Redo", "M15,6 L19,10 L15,14 M19,10 H10 Q5,10 5,14.5 Q5,19 10,19 H13", false),
        new("add", "加入", "Add", "M12,5 V19 M5,12 H19", false),
        // S6.83e (Q6 A): the right-click menu's row of buttons
        new("cut", "剪下", "Cut", "M8.5,15.5 L17,4 M15.5,15.5 L7,4 M8.5,15.5 A2.75,2.75 0 1 1 8.49,15.5 Z M15.5,15.5 A2.75,2.75 0 1 0 15.51,15.5 Z", false),
        new("paste", "貼上", "Paste", "M9,4.5 H7 Q6,4.5 6,5.5 V19.5 Q6,20.5 7,20.5 H17 Q18,20.5 18,19.5 V5.5 Q18,4.5 17,4.5 H15 M9.5,3.5 H14.5 Q15,3.5 15,4 V6 Q15,6.5 14.5,6.5 H9.5 Q9,6.5 9,6 V4 Q9,3.5 9.5,3.5 Z M9,11 H15 M9,14.5 H15 M9,18 H13", false),
        new("delete", "刪除", "Delete", "M5,7 H19 M10,7 V5 H14 V7 M7,7 L8,19 Q8.1,20 9,20 H15 Q15.9,20 16,19 L17,7", false),
        new("up", "上移", "Move up", "M12,19 V5 M6.5,10.5 L12,5 L17.5,10.5", false),
        new("down", "下移", "Move down", "M12,5 V19 M6.5,13.5 L12,19 L17.5,13.5", false),
        new("rotate", "旋轉", "Rotate", "M19,12 A7,7 0 1 1 16.9,7 M17,3.5 V7.5 H13", false),
        new("zoom-in", "放大", "Zoom in", "M10.5,4 A6.5,6.5 0 1 1 10.5,17 A6.5,6.5 0 1 1 10.5,4 Z M15.2,15.2 L20,20 M8,10.5 H13 M10.5,8 V13", false),
        new("zoom-out", "縮小", "Zoom out", "M10.5,4 A6.5,6.5 0 1 1 10.5,17 A6.5,6.5 0 1 1 10.5,4 Z M15.2,15.2 L20,20 M8,10.5 H13", false),
        new("close", "關閉", "Close", "M6,6 L18,18 M18,6 L6,18", false),
        new("more", "更多", "More", "M4.8,12 A1.2,1.2 0 1 1 7.2,12 A1.2,1.2 0 1 1 4.8,12 Z M10.8,12 A1.2,1.2 0 1 1 13.2,12 A1.2,1.2 0 1 1 10.8,12 Z M16.8,12 A1.2,1.2 0 1 1 19.2,12 A1.2,1.2 0 1 1 16.8,12 Z", false),
        new("info", "資訊", "Information", "M12,3.5 A8.5,8.5 0 1 1 12,20.5 A8.5,8.5 0 1 1 12,3.5 Z M12,11 V16.5 M12,7.8 L12.01,7.8", false),
        new("warning", "警告", "Warning", "M12,4 L21,19.5 H3 Z M12,10 V14 M12,16.8 L12.01,16.8", false),
        // S4.10 R2: ③'s icon toolbar and action rail
        new("reset", "重置", "Reset", "M4.5,12 A7.5,7.5 0 1 0 6.7,6.7 M4,4.2 V7.5 H7.3 M12,8.5 V12 L14.5,13.5", false),
        new("turn-left", "向左轉", "Turn left", "M5,12 A7,7 0 1 0 7.1,7 M7,3.5 V7.5 H11", false),
        new("mirror-h", "水平鏡像", "Mirror horizontally", "M12,3.5 V20.5 M9.5,7 L4,17 H9.5 Z M14.5,7 L20,17 H14.5 Z", false),
        new("mirror-v", "垂直鏡像", "Mirror vertically", "M3.5,12 H20.5 M7,9.5 L17,4 V9.5 Z M7,14.5 L17,20 V14.5 Z", false),
        new("text", "文字", "Text", "M5,6 V4.5 H19 V6 M12,4.5 V19.5 M9.5,19.5 H14.5", false),
        new("page-ocr", "頁面 OCR", "Page OCR", "M4,8 V4 H8 M16,4 H20 V8 M20,16 V20 H16 M8,20 H4 V16 M8,9 H16 M8,12 H16 M8,15 H13", false),
        new("shape", "圖形", "Shape", "M4,10 H12 V18 H4 Z M15,4 A5,5 0 1 1 15,14 A5,5 0 1 1 15,4 Z", false),
        new("picture", "圖片", "Picture", "M5,5 H19 Q20,5 20,6 V18 Q20,19 19,19 H5 Q4,19 4,18 V6 Q4,5 5,5 Z M4,16 L9,11 L13,15 L15.5,12.5 L20,17 M15.5,8.5 L15.51,8.5", false),
        new("layer", "圖層", "Layer", "M12,4 L20,8.5 L12,13 L4,8.5 Z M4,12.5 L12,17 L20,12.5 M4,16 L12,20.5 L20,16", false),
        new("pdf-tools", "PDF 工具", "PDF tools", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M9,12 H15 M9,15.5 H13", false),
        new("width", "粗細", "Width", "M4,7 H20 M4,12 H20 M4,17 H20", false),
        // S4.10 R3: ①'s source bar and rail
        new("add-file", "加入檔案", "Add files", "M7,3.5 H13.5 L17.5,7.5 V12 M13.5,3.5 V7.5 H17.5 M11,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 M17,14.5 V20.5 M14,17.5 H20", false),
        new("enhance", "影像增強", "Enhancement", "M10,4 L11.6,8.4 L16,10 L11.6,11.6 L10,16 L8.4,11.6 L4,10 L8.4,8.4 Z M17,14 L17.8,16.2 L20,17 L17.8,17.8 L17,20 L16.2,17.8 L14,17 L16.2,16.2 Z", false),
        new("watermark", "浮水印", "Watermark", "M7,3.5 H17 Q18,3.5 18,4.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M9,15.5 L15,8.5 M9,18 H15", false),
        // S4.10 R4: ②'s and ⑥'s toolbars and rails
        new("supplement", "選擇補缺素材", "Choose supplement", "M5,5.5 Q5,4.5 6,4.5 H13 V9 Q13,10 14,10 H18.5 V19 Q18.5,20 17.5,20 H6 Q5,20 5,19 Z M13,4.5 L18.5,10 M9,15 H14.5 M11.75,12.25 V17.75", false),
        new("insert-after", "插入到目前頁之後", "Insert after current page", "M5,4.5 H13 Q14,4.5 14,5.5 V10.5 Q14,11.5 13,11.5 H5 Q4,11.5 4,10.5 V5.5 Q4,4.5 5,4.5 Z M9,15 V18 Q9,19.5 10.5,19.5 H18.5 M15.5,16.5 L18.5,19.5 L15.5,22.5", false),
        new("duplicate", "複製所選頁", "Duplicate pages", "M9,8 H18 Q19,8 19,9 V19 Q19,20 18,20 H9 Q8,20 8,19 V9 Q8,8 9,8 Z M5,15.5 V5 Q5,4 6,4 H15.5", false),
        new("frame", "框選", "Boxes", "M4,8 V5 Q4,4 5,4 H8 M16,4 H19 Q20,4 20,5 V8 M20,16 V19 Q20,20 19,20 H16 M8,20 H5 Q4,20 4,19 V16", false),
        new("detect", "自動框選", "Find documents", "M4,8 V5 Q4,4 5,4 H8 M16,4 H19 Q20,4 20,5 V8 M20,16 V19 Q20,20 19,20 H16 M8,20 H5 Q4,20 4,19 V16 M12,8 L12.9,11.1 L16,12 L12.9,12.9 L12,16 L11.1,12.9 L8,12 L11.1,11.1 Z", false),
        new("add-box", "新增框", "Add box", "M4,8 V5 Q4,4 5,4 H8 M16,4 H19 Q20,4 20,5 V8 M20,16 V19 Q20,20 19,20 H16 M8,20 H5 Q4,20 4,19 V16 M12,8.5 V15.5 M8.5,12 H15.5", false),
        new("delete-box", "刪除框", "Delete box", "M4,8 V5 Q4,4 5,4 H8 M16,4 H19 Q20,4 20,5 V8 M20,16 V19 Q20,20 19,20 H16 M8,20 H5 Q4,20 4,19 V16 M9.5,9.5 L14.5,14.5 M14.5,9.5 L9.5,14.5", false),
        new("rectify", "透視校正", "Straighten", "M4,6 L10,4.5 L10.5,12.5 L3.5,13 Z M13.5,13 H20 V19.5 H13.5 Z M11.5,16 Q8,17 7,15", false),
        new("light", "光線", "Light", "M12,8 A4,4 0 1 1 12,16 A4,4 0 1 1 12,8 Z M12,3.5 V5.5 M12,18.5 V20.5 M3.5,12 H5.5 M18.5,12 H20.5 M6,6 L7.4,7.4 M16.6,16.6 L18,18 M6,18 L7.4,16.6 M16.6,7.4 L18,6", false),
        new("format", "輸出格式", "Output format", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M9,13 H15 V17 H9 Z", false),
        // S4.10 R5: the notes centre (replacing ☰ 🔍 ⋮ ⇪ 🎙 🔗 ← ◎ ▭ and the whiteboard's text buttons)
        new("search", "搜尋", "Search", "M10.5,4 A6.5,6.5 0 1 1 10.5,17 A6.5,6.5 0 1 1 10.5,4 Z M15.2,15.2 L20,20", false),
        new("mic", "有錄音", "Has a recording", "M9.5,5 Q9.5,3 12,3 Q14.5,3 14.5,5 V11.5 Q14.5,13.5 12,13.5 Q9.5,13.5 9.5,11.5 Z M6.5,10.5 Q6.5,17 12,17 Q17.5,17 17.5,10.5 M12,17 V20.5 M9,20.5 H15", false),
        new("link", "連結", "Links", "M10,14 L14,10 M8.5,11.5 L6.5,13.5 Q4,16 6.5,18.5 Q9,21 11.5,18.5 L13.5,16.5 M10.5,7.5 L12.5,5.5 Q15,3 17.5,5.5 Q20,8 17.5,10.5 L15.5,12.5", false),
        new("back", "返回", "Back", "M19,12 H5 M10.5,6.5 L5,12 L10.5,17.5", false),
        new("import-pdf", "匯入 PDF", "Import PDF", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M12,10 V17 M9,14 L12,17 L15,14", false),
        new("graph", "關係圖", "Graph", "M4,7 A2,2 0 1 1 8,7 A2,2 0 1 1 4,7 Z M15,6 A2,2 0 1 1 19,6 A2,2 0 1 1 15,6 Z M10,17 A2,2 0 1 1 14,17 A2,2 0 1 1 10,17 Z M8,6.8 L15,6.2 M7,8.8 L11,15.2 M16,7.8 L13,15.2", false),
        new("board", "白板", "Whiteboards", "M4,5 H20 Q21,5 21,6 V18 Q21,19 20,19 H4 Q3,19 3,18 V6 Q3,5 4,5 Z M6.5,8 H11 V12 H6.5 Z M13.5,11 H18 V16 H13.5 Z M11,10 L13.5,13", false),
        new("add-text", "加文字", "Add text", "M4,6 V4.5 H15 V6 M9.5,4.5 V17 M7.5,17 H11.5 M18,13 V20 M14.5,16.5 H21.5", false),
        new("add-note", "加筆記", "Add note", "M7,3.5 H15 Q16.5,3.5 16.5,5 V11 M10,20.5 H7 Q5.5,20.5 5.5,19 V5 Q5.5,3.5 7,3.5 M8.5,8 H13 M8.5,11.5 H12 M17,14.5 V20.5 M14,17.5 H20", false),
        new("add-page", "加 PDF 頁", "Add PDF page", "M7,3.5 H13.5 L17.5,7.5 V12 M13.5,3.5 V7.5 H17.5 M11,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 M8.5,12 H12 M17,14.5 V20.5 M14,17.5 H20", false),
        new("group", "群組", "Group", "M4,4 H7 M10,4 H14 M17,4 H20 V7 M20,10 V14 M20,17 V20 H17 M14,20 H10 M7,20 H4 V17 M4,14 V10 M4,7 V4 M7.5,8 H11 V11.5 H7.5 Z M13,12.5 H16.5 V16 H13 Z", false),
        new("connect", "連線", "Connect", "M3.5,4.5 H9.5 V10.5 H3.5 Z M14.5,13.5 H20.5 V19.5 H14.5 Z M9.5,7.5 Q15,7.5 17.5,13.5 M15,12 L17.5,13.5 L19,11", false),
        new("align", "對齊", "Align", "M4,4 V20 M7,7 H17 V10.5 H7 Z M7,13.5 H13 V17 H7 Z", false),
        new("rescan", "重新掃描", "Scan again", "M19,12 A7,7 0 0 1 7,17 M5,12 A7,7 0 0 1 17,7 M17,3.5 V7.5 H13 M7,20.5 V16.5 H11", false),
        // S4.12: the ⑤ report toolbar
        new("page-prev", "上一頁", "Previous page", "M14.5,6 L8.5,12 L14.5,18", false),
        new("page-next", "下一頁", "Next page", "M9.5,6 L15.5,12 L9.5,18", false),
        new("pen", "畫筆", "Pen", "M5,19 L6,15 L15.5,5.5 Q16.5,4.5 17.5,5.5 L18.5,6.5 Q19.5,7.5 18.5,8.5 L9,18 Z M13.5,7.5 L16.5,10.5", false),
        new("laser", "雷射筆", "Laser pointer", "M9.5,12 A2.5,2.5 0 1 0 14.5,12 A2.5,2.5 0 1 0 9.5,12 Z M12,4 V6.5 M12,17.5 V20 M4,12 H6.5 M17.5,12 H20 M6.5,6.5 L8,8 M16,16 L17.5,17.5 M17.5,6.5 L16,8 M8,16 L6.5,17.5", false),
        new("eraser", "橡皮擦", "Eraser", "M8,19.5 L4.8,16.3 Q4,15.5 4.8,14.7 L13.2,6.3 Q14,5.5 14.8,6.3 L19.2,10.7 Q20,11.5 19.2,12.3 L12,19.5 Z M8.5,11 L14.5,17 M8,19.5 H19", false),
        new("clear-page", "清除本頁", "Clear page", "M7,3.5 H17 Q18.5,3.5 18.5,5 V19 Q18.5,20.5 17,20.5 H7 Q5.5,20.5 5.5,19 V5 Q5.5,3.5 7,3.5 Z M9.5,9.5 L14.5,14.5 M14.5,9.5 L9.5,14.5", false),
        new("line-thin", "細", "Thin", "M5,12 H19", false),
        new("line-thick", "粗", "Thick", "M5.5,10 H18.5 Q20,10 20,12 Q20,14 18.5,14 H5.5 Q4,14 4,12 Q4,10 5.5,10 Z", false),
        new("thumbnails", "縮圖", "Thumbnails", "M4.5,5 H9.5 V10 H4.5 Z M4.5,14 H9.5 V19 H4.5 Z M12.5,6.5 H19.5 M12.5,8.5 H17 M12.5,15.5 H19.5 M12.5,17.5 H17", false),
        new("lock", "已加密", "Encrypted", "M6.5,11 H17.5 V20 H6.5 Z M9,11 V7 A3,3 0 1 1 15,7 V11 M12,15 V17", false),
        new("signature", "含數位簽章", "Has digital signatures", "M4,18 Q8,16 9,13 Q12,6 9,6 Q6,7 7,12 Q8,16 11,16 Q13,16 15,13 Q16,17 20,15 M4,20 H20", false),
        new("form", "含表單欄位", "Has form fields", "M6,4 H18 V20 H6 Z M9,8 H15 M9,12 H15 M9,16 H13", false),
        new("annotation", "含註解", "Has annotations", "M4,5 H20 V16 H11 L6,20 V16 H4 Z M8,9 H16 M8,12 H14", false),
        // S6.31 (D2 A, H1 A): the lists of files and projects, and the note editor (replacing the text symbols)
        new("file", "檔案", "File", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18", false),
        new("file-text", "文字檔", "Text file", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M9,11 H15 M9,14 H15 M9,17 H13", false),
        new("doc-note", "文件筆記", "Document note", "M6.5,4 H17.5 Q19.5,4 19.5,6 V18 Q19.5,20 17.5,20 H6.5 Q4.5,20 4.5,18 V6 Q4.5,4 6.5,4 Z M8.5,8.5 H12.5 M8.5,12 H15.5 M8.5,15.5 H15.5", false),
        new("file-pdf", "PDF 檔", "PDF file", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M10,17.5 V11.5 H12.3 A1.75,1.75 0 0 1 12.3,15 H10", false),
        new("file-office", "Office 檔", "Office file", "M7,3.5 H14 L18,7.5 V19.5 Q18,20.5 17,20.5 H7 Q6,20.5 6,19.5 V4.5 Q6,3.5 7,3.5 Z M14,3.5 V7.5 H18 M9,11.5 H15 V17 H9 Z M9,14.2 H15 M12,11.5 V17", false),
        new("file-audio", "音訊檔", "Audio file", "M9,17 V6.5 L18.5,4.5 V15.5 M9,17 A2.4,2.4 0 1 1 4.2,17 A2.4,2.4 0 1 1 9,17 Z M18.5,15.5 A2.4,2.4 0 1 1 13.7,15.5 A2.4,2.4 0 1 1 18.5,15.5 Z", false),
        new("program", "程式", "Program", "M5,5 H19 Q20.5,5 20.5,6.5 V17.5 Q20.5,19 19,19 H5 Q3.5,19 3.5,17.5 V6.5 Q3.5,5 5,5 Z M7.5,9.5 L10,12 L7.5,14.5 M12.5,14.5 H16.5", false),
        new("drive", "磁碟機", "Drive", "M5.5,6 H18.5 L20.5,13.5 V17 Q20.5,18.5 19,18.5 H5 Q3.5,18.5 3.5,17 V13.5 Z M3.5,13.5 H20.5 M16,16 H17", false),
        new("pin", "固定", "Pin", "M9,4 H15 M10,4 V10 L7,13.5 H17 L14,10 V4 M12,13.5 V20", false),
        new("unpin", "取消固定", "Unpin", "M9,4 H15 M10,4 V10 L7,13.5 H17 L14,10 V4 M12,13.5 V20 M4.5,4.5 L19.5,19.5", false),
        new("star", "快速存取", "Quick access", "M12,4 L14.4,9.2 L20,9.9 L15.9,13.8 L17,19.4 L12,16.6 L7,19.4 L8.1,13.8 L4,9.9 L9.6,9.2 Z", false),
        new("project-group", "專案群組", "Project group", "M4,4.5 H10 V10.5 H4 Z M14,4.5 H20 V10.5 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z", false),
    ];

    private static readonly Dictionary<string, LeafGlyph> ById = All.ToDictionary(g => g.Id, StringComparer.Ordinal);
    private static readonly Dictionary<string, Geometry> Geometries = [];

    public static LeafGlyph Get(string id) => ById.TryGetValue(id, out var g) ? g : throw new KeyNotFoundException("no glyph " + id);

    public static string Name(string id, bool english) => DuplexScanPDF.Dsp.ShellText.Pick(english, Get(id).Zh, Get(id).En);

    /// <summary>S6.59 (M3 A): the icon names, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() => All.Select(g => (g.Zh, g.En));

    /// <summary>Stroke width in device-independent pixels for an icon seen at <paramref name="size"/>: 1.75 at 16,
    /// 2 at 24, 3.5 at 48, straight lines in between (spec 1.5).</summary>
    public static double StrokeWidth(double size) =>
        size <= 16 ? 1.75 : size <= 24 ? 1.75 + (size - 16) / 8 * 0.25 : size <= 48 ? 2 + (size - 24) / 24 * 1.5 : 3.5 * size / 48;

    public static Geometry Geometry(string id)
    {
        if (!Geometries.TryGetValue(id, out var g)) Geometries[id] = g = Avalonia.Media.Geometry.Parse(Get(id).Path);
        return g;
    }

    /// <summary>Draws glyph <paramref name="id"/> into <paramref name="box"/> (kept square, centred).</summary>
    public static void Draw(DrawingContext ctx, string id, Rect box, IBrush brush)
    {
        double side = Math.Min(box.Width, box.Height);
        if (side <= 0) return;
        double scale = side / Design;
        var origin = new Point(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2);
        var pen = new Pen(brush, StrokeWidth(side) / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
            ctx.DrawGeometry(null, pen, Geometry(id));
    }
}

/// <summary>Shows one <see cref="LeafGlyphs"/> glyph at the control's size in <see cref="Foreground"/> (by default
/// the theme's LeafText). Sets its accessible name from the glyph unless one is given.</summary>
public sealed class LeafIcon : Control
{
    public static readonly StyledProperty<string> GlyphProperty = AvaloniaProperty.Register<LeafIcon, string>(nameof(Glyph), "more");
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<LeafIcon, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<bool> EnglishProperty = AvaloniaProperty.Register<LeafIcon, bool>(nameof(English));

    static LeafIcon() => AffectsRender<LeafIcon>(GlyphProperty, ForegroundProperty);

    public LeafIcon()
    {
        Width = Height = 24;
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(LeafColors.Key("Text"));
        Describe();
    }

    public string Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool English { get => GetValue(EnglishProperty); set => SetValue(EnglishProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GlyphProperty || change.Property == EnglishProperty) Describe();
    }

    /// <summary>Accessible name and tooltip from the glyph (Copilot R0 review 4: tooltips on every icon). Inside a
    /// button the icon does not take the pointer, so the button's own tooltip shows.</summary>
    private void Describe()
    {
        string name = LeafGlyphs.Name(Glyph, English);
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, name);
    }

    public override void Render(DrawingContext context)
    {
        if (Foreground is { } brush) LeafGlyphs.Draw(context, Glyph, new Rect(Bounds.Size), brush);
    }
}
