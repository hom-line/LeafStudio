# Third-party notices of the workbench and the services from Leaf Stem (S6.60, S6.61)

`app\LeafStem.Core`, `app\LeafStem.Engine`, `app\LeafStem.Workspace` and the language rules in `app\LeafStem.UI\Syntax` come from Leaf Stem v5.4.0 (commit `3cade0c`), the
user's own project, handed over on 2026-12-20. `app\LeafStem.UI` uses one package, AvaloniaEdit; the others use
none. They bring no binary files of their own.

Leaf Stem's own notices say that it draws **conceptual inspiration** from two open-source projects. What of it is in these
three projects:

| Project | What Leaf Stem says it inspired | Here |
|---|---|---|
| Plinth, https://github.com/Scorp1o117/plinth | GGUF header probing, hardware fit, model downloading, hosting `llama-server`, telemetry | Only the GGUF reader for local files (`LeafStem.Engine\Binary`) |
| Orca, https://github.com/stablyai/orca | Markdown memory files, parallel agents, CLI bridging, the side-by-side Diff review | The Diff engine (`LeafStem.Workspace\Review`) and the sandbox for proposals (`LeafStem.Engine\Sandbox`) |

Whether code was copied from either cannot be told from Leaf Stem's source: CLAIM_ONLY. The user has to confirm it before a
release: since S6.61 the main program contains these projects.

Not taken over: Avalonia UI (Leaf Studio has its own notice), CommunityToolkit.Mvvm, xUnit.net, LibVLC, PDFtoImage, PdfPig,
llama.cpp and Leaf Stem's bundled engine files.

## AvaloniaEdit 12.0.0 (the code view of the workbench)

NuGet package `Avalonia.AvaloniaEdit` 12.0.0, https://github.com/AvaloniaUI/AvaloniaEdit. The package names its licence (MIT) and its
copyright line, and has no licence file; the text below is the standard MIT licence with that line. AvaloniaEdit is a port of
AvalonEdit (https://github.com/icsharpcode/AvalonEdit, MIT).

MIT License

Copyright 2017-2026 © The AvaloniaUI Project

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR
ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH
THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
