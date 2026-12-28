# Third-party components of Leaf Chat's runtime (S6.42)

Leaf Studio starts llama.cpp's `llama-server.exe` to run the Leaf Chat model on this computer (Z3 A). The user agreed to
the download on 2026-12-10. The files are not in git: they are in `models\runtime\`, each listed with its SHA-256 in
`models\runtime\RUNTIME.json`, whose own SHA-256 is pinned in `app\Dsp.UI\HomeChat\ChatRuntime.cs`
(`5ddb0950addd1382a99c0727c5827150ea802b5ce52cf09e947a6a0f4ca4705c`).

| Component | Version | Licence | Files |
|---|---|---|---|
| llama.cpp / ggml | release b13098, commit 7b9a6d7ec, `llama-b13098-bin-win-cpu-x64.zip` (SHA-256 `edb9bea2c1365f09508dbe6e1090e31c20ba4c3af64540494da4bef56b120283`) | MIT | `llama-server.exe`, `llama-server-impl.dll`, `llama-common.dll`, `llama.dll`, `mtmd.dll`, `ggml.dll`, `ggml-base.dll`, `ggml-cpu-*.dll` (14) |
| LLVM OpenMP runtime | as shipped in the same zip | Apache-2.0 WITH LLVM-exception | `libomp.dll` (licence text: `models\runtime\LICENSE-LLVM-OpenMP`) |

Only these 22 files and the licence file were taken from the zip; its other programs (llama-cli, llama-bench, the RPC
server and RPC backend, and the rest) were left out.

## llama.cpp licence (from https://github.com/ggml-org/llama.cpp/blob/7b9a6d7ec/LICENSE)

```
MIT License

Copyright (c) 2023-2026 The ggml authors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
