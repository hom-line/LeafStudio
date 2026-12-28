# S6.18 (V7 A): opens Leaf's Word and Excel exports with the real Word and Excel (16) through their automation
# interfaces, read-only, with macros forced off, and writes what Office reads back to a JSON report. Nothing is
# saved or changed; each file is closed without saving. Run by hand:
#   pwsh -File tools\check_office_exports.ps1 -Folder <folder with .docx/.xlsx> -Report <new report .json>
param(
    [Parameter(Mandatory = $true)][string]$Folder,
    [Parameter(Mandatory = $true)][string]$Report
)
$ErrorActionPreference = 'Stop'
if (Test-Path $Report) { throw "the report must be a new file: $Report" }
$results = [System.Collections.Generic.List[object]]::new()
function Release($o) { if ($null -ne $o) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($o) } }

$docs = @(Get-ChildItem $Folder -Filter *.docx -File)
if ($docs.Count -gt 0) {
    $word = New-Object -ComObject Word.Application
    try {
        $word.Visible = $false
        $word.DisplayAlerts = 0
        $word.AutomationSecurity = 3                     # msoAutomationSecurityForceDisable
        foreach ($f in $docs) {
            $entry = [ordered]@{ file = $f.Name; app = 'Word ' + $word.Version; opened = $false }
            try {
                # Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles)
                $doc = $word.Documents.Open($f.FullName, $false, $true, $false)
                $entry.opened = $true
                $entry.paragraphs = $doc.Paragraphs.Count
                $entry.tables = $doc.Tables.Count
                $entry.pictures = $doc.InlineShapes.Count
                $entry.hyperlinks = $doc.Hyperlinks.Count
                $entry.headings = @(for ($i = 1; $i -le $doc.Paragraphs.Count; $i++) {
                    $p = $doc.Paragraphs.Item($i)
                    if ($p.OutlineLevel -le 6) { [string]$p.OutlineLevel + ':' + $p.Range.Text.Trim() }
                })
                $entry.text = $doc.Content.Text.Substring(0, [Math]::Min(400, $doc.Content.Text.Length))
                $doc.Close($false)
            }
            catch { $entry.error = $_.Exception.Message }
            $results.Add([pscustomobject]$entry)
        }
    }
    finally { $word.Quit(); Release $word }
}

$books = @(Get-ChildItem $Folder -Filter *.xlsx -File)
if ($books.Count -gt 0) {
    $excel = New-Object -ComObject Excel.Application
    try {
        $excel.Visible = $false
        $excel.DisplayAlerts = $false
        $excel.AutomationSecurity = 3
        foreach ($f in $books) {
            $entry = [ordered]@{ file = $f.Name; app = 'Excel ' + $excel.Version; opened = $false }
            try {
                # Open(FileName, UpdateLinks, ReadOnly)
                $wb = $excel.Workbooks.Open($f.FullName, 0, $true)
                $entry.opened = $true
                $entry.sheets = @(foreach ($s in $wb.Worksheets) {
                    $used = $s.UsedRange
                    $rows = @(for ($r = 1; $r -le [Math]::Min(5, $used.Rows.Count); $r++) {
                        (@(for ($c = 1; $c -le [Math]::Min(8, $used.Columns.Count); $c++) { $s.Cells.Item($r, $c).Text }) -join ' | ')
                    })
                    [ordered]@{ name = $s.Name; rows = $used.Rows.Count; columns = $used.Columns.Count; first_rows = $rows
                                formulas = [bool]$used.HasFormula }
                })
                $wb.Close($false)
            }
            catch { $entry.error = $_.Exception.Message }
            $results.Add([pscustomobject]$entry)
        }
    }
    finally { $excel.Quit(); Release $excel }
}

$json = [ordered]@{ schema = 'leaf.office-export-check/1'; folder = $Folder; checked = $results } | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($Report, $json.Replace("`r`n", "`n") + "`n", (New-Object Text.UTF8Encoding $false))
$results | ForEach-Object { $_.file + ': ' + $(if ($_.opened) { 'opened' } else { 'NOT opened: ' + $_.error }) }
