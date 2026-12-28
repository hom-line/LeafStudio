# Third-party components of the notes screens (Notes.UI / Notes.Desktop / Notes.UI.Tests)

Notes.Core has no third-party package (only Microsoft.NETCore.App). The notes screens use Avalonia and the packages
it brings in. All versions are pinned by `packages.lock.json` in each project and restored from the local NuGet cache.
Licence types below are read from each package's own `.nuspec` in the local NuGet cache (2026-11-10).

| Package | Version | Licence | Used by |
|---|---|---|---|
| Avalonia | 12.1.4 | MIT | UI, Desktop, Tests |
| Avalonia.Themes.Fluent | 12.1.4 | MIT | UI, Desktop, Tests |
| Avalonia.Fonts.Inter | 12.1.4 | MIT (package); Inter font: SIL OFL 1.1 | via Themes.Fluent |
| Avalonia.Desktop, .Win32, .X11, .Native, .FreeDesktop, .FreeDesktop.AtSpi | 12.1.4 | MIT | Desktop |
| Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Remote.Protocol | 12.1.4 | MIT | UI, Desktop, Tests |
| Avalonia.Headless | 12.1.4 | MIT | Tests only (not shipped) |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause (ANGLE Project, LICENSE file in the package) | Desktop (Windows) |
| Avalonia.BuildServices | 11.3.2 | MIT | build time only; its statistics target is disabled (see below) |
| SkiaSharp (+ NativeAssets.Win32 / Linux / macOS / WebAssembly) | 3.119.4 | MIT (Skia itself: BSD-3-Clause) | UI, Desktop, Tests |
| HarfBuzzSharp (+ NativeAssets.Win32 / Linux / macOS / WebAssembly) | 8.3.1.3 | MIT (HarfBuzz itself: "Old MIT") | UI, Desktop, Tests |
| MicroCom.Runtime | 0.11.6 | MIT | Desktop |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Desktop (Linux only) |

Before a public release the full licence texts must be shipped with the program (an item for the release stage,
not done in N1).

## No network (CLAUDE.md rule 8)

Avalonia.BuildServices sends anonymous build statistics from an MSBuild target named `AvaloniaStats`.
`notes/Directory.Build.targets` replaces that target with an empty one, and the BAT files set
`AVALONIA_TELEMETRY_OPTOUT=1` as a second guard. The N1 test `no-avalonia-telemetry` checks both.
The program itself has no network code (checked by the tests `no-network-code` and `no-avalonia-telemetry`).
