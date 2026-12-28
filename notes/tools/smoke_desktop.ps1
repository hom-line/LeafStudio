# NC desktop smoke (CLAUDE.md rule 6 and section 3): opens the real notes window 5 times on 216 generated
# notes (own throw-away data folder, never the user's notes), records the longest gap between 16 ms UI-thread
# ticks, and writes the run files plus a summary (median) to -Evidence. Automated only.
#   -Scenario open        (N1) the grid loads. Run 1 starts with no index cache (first open); runs 2-5 use the cache.
#                         Files: smoke_run<N>.json, smoke_summary.json.
#   -Scenario pdf-import  (N2) also opens the PDF import screen on 200 PDFs (copied from -Fixtures, else written on the spot, S6.83i),
#                         waits for every engine check and thumbnail, turns the 33-page PDF into a new note and waits
#                         for the rescan. Every run must keep the gap < 1.5 s, show the list text within 1 s and
#                         create the note. Uses the installed engine (engine\bin). Files: smoke_pdf-import_run<N>.json,
#                         smoke_pdf-import_summary.json. (S6.83i: no exit 3 now; the PDFs are written when -Fixtures is missing.)
#   -Scenario graph       (N4) 2,000 notes (NC-D7): opens the relationship graph on all of them, zooms and moves
#                         while the layout settles, switches to the 2-layer local graph, filters orphans, back to all.
#                         S6.83j: then rests on a note (card), opens it, goes back (same zoom and place).
#                         Every run: gap < 1.5 s, all 2,000 drawn. Files: smoke_graph_run<N>.json, smoke_graph_summary.json.
#   -Scenario link-edit   (N3) 2,000 notes: opens a note, 編輯文字, types [[ in the page text, times until the suggestion
#                         list is on screen, picks a title, saves and waits for the rescan. Every run: gap < 1.5 s, saved;
#                         median of [[ -> list shown < 0.3 s. Files: smoke_link-edit_run<N>.json, smoke_link-edit_summary.json.
#   -Scenario rename-sync (N3) "中心筆記" + 50 notes linking to it (-Count): renames it and 一起改 all 50. Every run: gap
#                         < 1.5 s, 51 files written. Files: smoke_rename-sync_run<N>.json, smoke_rename-sync_summary.json.
#   -Scenario canvas      (N5) a board of 500 cards + 800 lines (50 PDF page cards of the engine's 33-page test PDF,
#                         100 note cards) next to 216 notes: opens it, zooms / moves while the pages are drawn, box selects
#                         200 cards, moves them, saves. Every run: gap < 1.5 s, 50 page pictures without problems, 200
#                         selected, saved. Uses the installed engine. Files: smoke_canvas_run<N>.json, smoke_canvas_summary.json.
#                         (S6.83i: the PDF is written when -Fixtures is missing.)
param([Parameter(Mandatory = $true)][string]$Evidence, [int]$Count = 0, [int]$Runs = 5, [double]$Seconds = 0,
      [ValidateSet('open', 'pdf-import', 'graph', 'link-edit', 'rename-sync', 'canvas')][string]$Scenario = 'open', [int]$Pdfs = 200, [string]$Fixtures = '')
$ErrorActionPreference = 'Stop'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$notes = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $notes 'Notes.Desktop\bin\Release\net10.0\DuplexScanPDF.Notes.exe'
$tests = Join-Path $notes 'Notes.UI.Tests\bin\Release\net10.0\DuplexScanPDF.Notes.UI.Tests.dll'
if ($Count -le 0) { $Count = if ($Scenario -in 'graph', 'link-edit') { 2000 } elseif ($Scenario -eq 'rename-sync') { 50 } else { 216 } }
if ($Seconds -le 0) { $Seconds = if ($Scenario -eq 'open') { 6 } else { 60 } }
if ($Scenario -in 'pdf-import', 'canvas') {
    if (-not $Fixtures) { $Fixtures = Join-Path (Split-Path -Parent (Split-Path -Parent $notes)) 'DspEngine\tests\fixtures' }
    # S6.83i (I1 A, the user 2026-12-25): the old environment is gone; without its test files the PDFs are written on the spot
    if (-not (Test-Path (Join-Path $Fixtures 'gen-a5-pages-33.pdf'))) { $Fixtures = '' }
}
$prefix = if ($Scenario -eq 'open') { 'smoke' } else { "smoke_$Scenario" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('LeafStudio-test-notes-smoke-' + [Guid]::NewGuid().ToString('N'))
$corpus = Join-Path $work 'notes'
$data = Join-Path $work 'data'
$pdfDir = Join-Path $work 'pdfs'
New-Item -ItemType Directory -Force $corpus, $data | Out-Null
# No BOM: Set-Content -Encoding UTF8 (Windows PowerShell 5.1) writes one and System.Text.Json refuses it, which made
# the app silently use another notes folder before 2026-11-11 (PROGRESS NC2, found issue).
function Write-Json($object, $path) { [IO.File]::WriteAllText($path, ($object | ConvertTo-Json), (New-Object System.Text.UTF8Encoding($false))) }
try {
    if ($Scenario -eq 'rename-sync') { & dotnet $tests --make-corpus $corpus --count $Count --hub | Out-Null }
    else { & dotnet $tests --make-corpus $corpus --count $Count | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw 'corpus generation failed' }
    if ($Scenario -eq 'canvas') {
        if ($Fixtures) { & dotnet $tests --make-board $corpus --pdf (Join-Path $Fixtures 'gen-a5-pages-33.pdf') | Out-Null }
        else { & dotnet $tests --make-board $corpus --test-pdf | Out-Null }
        if ($LASTEXITCODE -ne 0) { throw 'board generation failed' }
        # every run saves the board after moving 200 cards: keep the generated one and put it back before each run
        $board = Get-ChildItem -LiteralPath $corpus -Filter '*.tncanvas' | Select-Object -First 1
        $boardCopy = Join-Path $work 'board_original.tncanvas'
        Copy-Item -LiteralPath $board.FullName -Destination $boardCopy
    }
    Write-Json @{ Version = 1; Roots = @($corpus) } (Join-Path $data 'roots.json')
    if ($Scenario -eq 'pdf-import') {
        if ($Fixtures) { & dotnet $tests --make-pdfs $pdfDir --count $Pdfs --fixtures $Fixtures | Out-Null }
        else { & dotnet $tests --make-pdfs $pdfDir --count $Pdfs | Out-Null }
        if ($LASTEXITCODE -ne 0) { throw 'PDF folder generation failed' }
        Write-Json @{ Version = 1; Folders = @($pdfDir) } (Join-Path $data 'pdf_sources.json')
    }
    $env:DSP_NOTES_DATA = $data
    $gaps = @(); $problems = @(); $listShown = @(); $checks = @(); $imports = @(); $saves = @()
    for ($i = 1; $i -le $Runs; $i++) {
        $out = Join-Path (Resolve-Path $Evidence) "${prefix}_run$i.json"
        if ($Scenario -eq 'open') { $out = Join-Path (Resolve-Path $Evidence) "smoke_run$i.json" }
        if ($Scenario -eq 'canvas') { Copy-Item -LiteralPath $boardCopy -Destination $board.FullName -Force }
        $p = Start-Process -FilePath $exe -ArgumentList @('--smoke', "$Seconds", "`"$out`"", '--scenario', $Scenario) -PassThru -Wait
        if ($p.ExitCode -ne 0 -or -not (Test-Path $out)) { throw "smoke run $i failed (exit $($p.ExitCode))" }
        $r = Get-Content $out -Raw | ConvertFrom-Json
        $gaps += [double]$r.max_ui_gap_s
        # the window must really have loaded the generated notes (+ the notes earlier runs created)
        $wantEntries = if ($Scenario -eq 'pdf-import') { $Count + $i } elseif ($Scenario -in 'rename-sync', 'canvas') { $Count + 1 } else { $Count }
        if ([int]$r.entries -ne $wantEntries) { $problems += "run ${i}: window listed $($r.entries) notes, expected $wantEntries" }
        if ($Scenario -in 'link-edit', 'rename-sync') {
            $x = $r.edit
            $saves += [double]$x.save_and_rescan_s
            if (-not $x.ok) { $problems += "run ${i}: scenario did not finish ($($x.error))" }
            if ($Scenario -eq 'link-edit') {
                $listShown += [double]$x.bracket_to_list_shown_s
                if ([double]$x.bracket_to_list_shown_s -lt 0) { $problems += "run ${i}: suggestion list never shown" }
                if ([int]$x.written -ne 1) { $problems += "run ${i}: $($x.written) files written, expected 1" }
                Write-Output ("smoke link-edit run {0}: max UI gap {1:0.000}s, [[ -> list shown {2:0.000}s, suggestions {3}, save+rescan {4:0.000}s, total {5:0.000}s" -f `
                    $i, $r.max_ui_gap_s, $x.bracket_to_list_shown_s, $x.suggestions, $x.save_and_rescan_s, $x.total_s)
            }
            else {
                if ([int]$x.rename_rows -ne $Count) { $problems += "run ${i}: dialog listed $($x.rename_rows) notes, expected $Count" }
                if ([int]$x.written -ne $Count + 1) { $problems += "run ${i}: $($x.written) files written, expected $($Count + 1)" }
                Write-Output ("smoke rename-sync run {0}: max UI gap {1:0.000}s, listed {2}, written {3}, write+rescan {4:0.000}s, total {5:0.000}s" -f `
                    $i, $r.max_ui_gap_s, $x.rename_rows, $x.written, $x.save_and_rescan_s, $x.total_s)
            }
        }
        elseif ($Scenario -eq 'canvas') {
            $x = $r.canvas
            $saves += [double]$x.save_s
            if (-not $x.ok) { $problems += "run ${i}: scenario did not finish ($($x.error))" }
            if ([int]$x.nodes -ne 500 -or [int]$x.edges -ne 800) { $problems += "run ${i}: board has $($x.nodes) cards / $($x.edges) lines, expected 500 / 800" }
            if ([int]$x.pdf_pictures -lt 50 -or [int]$x.pdf_problems -ne 0) { $problems += "run ${i}: $($x.pdf_pictures) page pictures, $($x.pdf_problems) with problems" }
            if ([int]$x.selected -ne 200) { $problems += "run ${i}: $($x.selected) selected, expected 200" }
            Write-Output ("smoke canvas run {0}: max UI gap {1:0.000}s, board shown {2:0.000}s, 50 pages drawn {3:0.000}s, moves {4}, selected {5}, move {6:0.000}s, save {7:0.000}s" -f `
                $i, $r.max_ui_gap_s, $x.board_shown_s, $x.pdf_pictures_s, $x.moves, $x.selected, $x.move_200_s, $x.save_s)
        }
        elseif ($Scenario -eq 'graph') {
            $x = $r.graph
            if (-not $x.ok) { $problems += "run ${i}: scenario did not finish ($($x.error))" }
            if ([int]$x.all_nodes -ne $Count) { $problems += "run ${i}: $($x.all_nodes) notes drawn, expected $Count" }
            # S6.83j (J10 A): the card under the pointer, one click opens, back keeps zoom and place
            if (-not $x.hover_card) { $problems += "run ${i}: no card under the pointer" }
            if (-not $x.click_opened) { $problems += "run ${i}: the note did not open" }
            if (-not $x.back_camera_kept) { $problems += "run ${i}: zoom or place changed after going back" }
            Write-Output ("smoke graph run {0}: max UI gap {1:0.000}s, first picture {2:0.000}s, layout settled {3:0.000}s, moves {4}, nodes all/local/orphans {5}/{6}/{7}, card {9:0.000}s, open {10:0.000}s, back {11:0.000}s (camera kept {12}), total {8:0.000}s" -f `
                $i, $r.max_ui_gap_s, $x.first_picture_s, $x.layout_settled_s, $x.moves_while_settling, $x.all_nodes, $x.local_nodes, $x.orphan_nodes, $x.total_s, $x.hover_card_s, $x.click_open_s, $x.back_s, $x.back_camera_kept)
        }
        elseif ($Scenario -eq 'pdf-import') {
            $x = $r.pdf_import
            $listShown += [double]$x.list_text_shown_s; $checks += [double]$x.checks_done_s; $imports += [double]$x.import_and_rescan_s
            if (-not $x.ok) { $problems += "run ${i}: note not created ($($x.error))" }
            if ([double]$x.list_text_shown_s -lt 0 -or [double]$x.list_text_shown_s -ge 1.0) { $problems += "run ${i}: list text after $($x.list_text_shown_s)s (limit 1 s)" }
            if ([int]$x.rows -ne $Pdfs) { $problems += "run ${i}: $($x.rows) rows listed, expected $Pdfs" }
            Write-Output ("smoke {0} run {1}: max UI gap {2:0.000}s, list text {3:0.000}s, checks+thumbnails {4:0.000}s, import+rescan {5:0.000}s, rows {6}, refused {7}, thumbnails {8}, pages {9}" -f `
                $Scenario, $i, $r.max_ui_gap_s, $x.list_text_shown_s, $x.checks_done_s, $x.import_and_rescan_s, $x.rows, $x.refused, $x.thumbnails, $x.pages)
        }
        else {
            Write-Output ("smoke run {0}: max UI gap {1:0.000}s, first tick {2:0.000}s, ticks {3}, notes {4}" -f $i, $r.max_ui_gap_s, $r.first_tick_s, $r.ticks, $r.entries)
        }
    }
    function Median($values) { $s = @($values | Sort-Object); return $s[[int][Math]::Floor($s.Count / 2)] }
    $median = Median $gaps
    if (($gaps | Measure-Object -Maximum).Maximum -ge 1.5) { $problems += 'a UI gap of 1.5 s or more' }
    $verdict = if ($problems.Count -eq 0) { 'AUTOMATED_PASS_ONLY' } else { 'FAIL' }
    $summary = [ordered]@{ scenario = $Scenario; notes = $Count; runs = $Runs; seconds = $Seconds; max_ui_gap_s = $gaps; median_max_ui_gap_s = $median; verdict = $verdict; problems = $problems }
    if ($Scenario -eq 'pdf-import') {
        $summary.pdfs = $Pdfs
        $summary.list_text_shown_s = $listShown; $summary.median_list_text_shown_s = Median $listShown
        $summary.checks_done_s = $checks; $summary.median_checks_done_s = Median $checks
        $summary.import_and_rescan_s = $imports; $summary.median_import_and_rescan_s = Median $imports
    }
    if ($Scenario -eq 'canvas') { $summary.save_s = $saves; $summary.median_save_s = Median $saves }
    if ($Scenario -in 'link-edit', 'rename-sync') {
        $summary.save_and_rescan_s = $saves; $summary.median_save_and_rescan_s = Median $saves
    }
    if ($Scenario -eq 'link-edit') {
        $summary.bracket_to_list_shown_s = $listShown; $summary.median_bracket_to_list_shown_s = Median $listShown
        if ($summary.median_bracket_to_list_shown_s -ge 0.3) { $problems += "median [[ -> list shown $($summary.median_bracket_to_list_shown_s)s (limit 0.3 s)"; $summary.problems = $problems; $summary.verdict = 'FAIL'; $verdict = 'FAIL' }
    }
    $summary | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $Evidence "${prefix}_summary.json")
    $label = if ($Scenario -eq 'open') { 'DESKTOP SMOKE' } else { "DESKTOP SMOKE $Scenario" }
    $extra = if ($Scenario -eq 'pdf-import') { (', list text median {0:0.000}s' -f $summary.median_list_text_shown_s) }
             elseif ($Scenario -eq 'link-edit') { (', [[ -> list median {0:0.000}s' -f $summary.median_bracket_to_list_shown_s) } else { '' }
    Write-Output ("{0}: median max UI gap {1:0.000}s over {2} runs{3} -> {4}" -f $label, $median, $Runs, $extra, $verdict)
    foreach ($p in $problems) { Write-Output "  problem: $p" }
    if ($verdict -eq 'FAIL') { exit 1 }
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
