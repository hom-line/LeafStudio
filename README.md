# Leaf Studio

[繁體中文](#繁體中文) · [English](#english)

[![Leaf Studio V1.0.0 宣傳片／trailer（YouTube）](docs/images/pv-v1.0.0.jpg)](https://youtu.be/yp7TbEVhLlc)

▶ 30 秒宣傳片 · 30-second trailer: https://youtu.be/yp7TbEVhLlc

Leaf Studio is a Windows desktop app for scanned documents, PDFs, handwritten
and Markdown notes, and a local AI assistant. It is written in C# on .NET 10
with Avalonia.

- **Authors:** hom-line
- **Leaf Chat model (Leaf-S1):** YuYu2247, https://huggingface.co/YuYu2247/Leaf-S1-2B
- **Licence:** MIT for Leaf Studio's own code (see `LICENSE`). The PDF engine is closed source and not in this repository.

## English

### Download

Get the installer or the portable zip from the
[Releases](https://github.com/hom-line/LeafStudio/releases) page. Both bring
their own .NET runtime. Check the file against `SHA256SUMS.txt` on the same page.

The files are not code-signed yet, so Windows SmartScreen may warn the first
time. Choose "More info", then "Run anyway", if the checksum matches.

### What it does

- Six PDF modes: combine pictures and PDFs into one PDF with text recognition,
  insert missing pages and reorder them, edit page content, translate a whole
  document side by side, present with a temporary pen, and straighten and
  fix photos of documents.
- A notes centre for handwritten notes and Markdown notes, with links and a graph,
  tasks and a board, version history, a health check and backup to a ZIP.
- A project canvas (turn it on in Settings → Experimental): a project's
  folders, files and notes as a tree. You can make, rename, move and delete
  files on it; deleted files go to the Recycle Bin, and Ctrl+Z undoes each step.
- A workbench with a file explorer, code editor, terminal, Git, a Python
  notebook and viewers. In the file explorer, a folder opens by itself when
  you hold a dragged file over it, and each drive shows how full it is.
- Leaf Chat, which runs a model on your own computer. Cloud models are optional;
  you enter their address and key yourself, and the app says clearly when a chat
  is sent to an outside service.
- Optional Google account sync and automatic updates. Both are off until you
  turn them on and agree.
- AI programs that connect over MCP get Leaf Studio's rules first
  ([docs/AI_RULES.md](docs/AI_RULES.md)): they can only propose changes, which
  you accept or refuse.

### Support

If Leaf Studio helps you, you are welcome to support it:

- Ko-fi: https://ko-fi.com/homline
- Crypto (NOWPayments): https://nowpayments.io/donation/homline

The app has the same links in Settings → About. It asks before opening your
browser and sends no data.

### Building from source

Requirements: Windows 10 or 11 (x64) and the .NET 10 SDK.

```powershell
dotnet build app/Shell.Desktop/Shell.Desktop.csproj -c Release
```

The program is `app/Shell.Desktop/bin/Release/net10.0/Leaf Studio.exe`.

A build from source differs from the released app:

- **No PDF engine.** DspEngine is closed source. PDF reading and writing do not
  work in a build from source.
- **No models.** The background-removal model and the chat model are not in
  this repository. The app shows where to get them.
- **No handwriting data.** `glyphsense_data/` ships only with the released app.

### Tests

The tests are console programs. For example:

```powershell
dotnet run --project app/Leaf.Contracts.Tests -c Release
```

Some tests need the engine, models, or test files that are not public. They are
not run here. The CI workflow runs the ones that need none of these.

### Platforms

Windows only for V1.0.0. Linux is planned for V1.0.1.

## 繁體中文

Leaf Studio 是 Windows 桌面程式，處理掃描文件、PDF、手寫和 Markdown 筆記，
也有在自己電腦上跑的 AI 助理。用 C#、.NET 10 和 Avalonia 寫成。

- **作者**：hom-line
- **Leaf Chat 模型（Leaf-S1）作者**：YuYu2247，https://huggingface.co/YuYu2247/Leaf-S1-2B
- **授權**：Leaf Studio 自己的程式碼用 MIT（見 `LICENSE`）。PDF 引擎是閉源的，不在這個 repo。

### 下載

到 [Releases](https://github.com/hom-line/LeafStudio/releases) 下載安裝版或可攜版，
兩種都自帶 .NET。下載後請和同一頁的 `SHA256SUMS.txt` 核對。

檔案還沒有程式碼簽章，第一次執行時 Windows SmartScreen 可能會警告。
核對雜湊值相符後，按「其他資訊」，再按「仍要執行」。

### 支持這個專案

如果 Leaf Studio 對你有幫助，歡迎請我喝杯咖啡：

- Ko-fi：https://ko-fi.com/homline
- 加密貨幣（NOWPayments）：https://nowpayments.io/donation/homline

程式裡「設定 → 關於」也有同樣的連結。按了會先問你，才會打開瀏覽器，不會傳送任何資料。

用 MCP 連上 Leaf Studio 的 AI 程式，會先收到使用規則（[docs/AI_RULES.md](docs/AI_RULES.md)）：只能提案，要你按了才會改。

### 從原始碼建置

需要 Windows 10 或 11（x64）和 .NET 10 SDK。

```powershell
dotnet build app/Shell.Desktop/Shell.Desktop.csproj -c Release
```

從原始碼建置的版本和正式版不同：

- **沒有 PDF 引擎**：DspEngine 是閉源的，PDF 的讀寫不能用。
- **沒有模型**：去背模型和聊天模型不在 repo 裡，程式會告訴你去哪裡拿。
- **沒有手寫資料**：`glyphsense_data/` 只放在正式版裡。

### 平台

V1.0.0 只有 Windows。Linux 預定在 V1.0.1。
