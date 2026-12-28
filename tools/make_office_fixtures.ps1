# S6.17 (O9 A): makes the Office test files with the real Word, Excel and PowerPoint (16) through their automation
# interfaces, so the importer is tested on files Office itself wrote. Run by hand, once (the tests only read the files
# and never need Office):  pwsh -File tools\make_office_fixtures.ps1
# Only new documents are made, saved into a new temporary folder, then copied to tests\fixtures\office with their
# SHA-256 in MANIFEST.json. No macro, no link out, nothing else is opened or changed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'tests\fixtures\office'
$work = Join-Path ([IO.Path]::GetTempPath()) ('leaf-office-fixtures-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $out, $work | Out-Null

# a 64x32 PNG: left half green, right half blue (made here, no file from elsewhere)
Add-Type -AssemblyName System.Drawing
$png = Join-Path $work 'picture.png'
$bmp = New-Object System.Drawing.Bitmap 64, 32
for ($x = 0; $x -lt 64; $x++) { for ($y = 0; $y -lt 32; $y++) { $bmp.SetPixel($x, $y, $(if ($x -lt 32) { [Drawing.Color]::FromArgb(0x33, 0xAA, 0x33) } else { [Drawing.Color]::FromArgb(0x33, 0x55, 0xCC) })) } }
$bmp.Save($png, [Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

function Release($o) { if ($null -ne $o) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($o) } }

# ------------------------------------------------------------------ Word
$word = New-Object -ComObject Word.Application
try {
    $word.Visible = $false
    $word.DisplayAlerts = 0
    $doc = $word.Documents.Add()
    $sel = $word.Selection
    function Para($style, $text) {
        $sel.Style = [int]$style
        $sel.TypeText($text)
        $sel.TypeParagraph()
    }
    Para -2 '報告標題'                        # wdStyleHeading1
    Para -1 '第一段文字。'                    # wdStyleNormal
    Para -3 '小節'                            # wdStyleHeading2
    $sel.Style = -1
    $sel.Range.ListFormat.ApplyBulletDefault()
    $sel.TypeText('甲項'); $sel.TypeParagraph(); $sel.TypeText('乙項'); $sel.TypeParagraph(); $sel.TypeText('丙項'); $sel.TypeParagraph()
    $sel.Range.ListFormat.RemoveNumbers()
    $sel.Range.ListFormat.ApplyNumberDefault()
    $sel.TypeText('第一步'); $sel.TypeParagraph(); $sel.TypeText('第二步'); $sel.TypeParagraph()
    $sel.Range.ListFormat.RemoveNumbers()
    $sel.TypeText('表格前的段落。'); $sel.TypeParagraph()
    $table = $doc.Tables.Add($sel.Range, 3, 3)
    $cells = @(@('品名', '數量', '備註'), @('筆', '2', '藍色'), @('紙', '500', 'A4'))
    for ($r = 1; $r -le 3; $r++) { for ($c = 1; $c -le 3; $c++) { $table.Cell($r, $c).Range.Text = $cells[$r - 1][$c - 1] } }
    $table.Cell(2, 3).Merge($table.Cell(3, 3))        # 備註 of both rows merged
    $sel.EndKey(6) | Out-Null                         # wdStory
    $sel.TypeParagraph()
    $pic = $sel.InlineShapes.AddPicture($png)
    $pic.AlternativeText = '綠藍測試圖'
    $sel.TypeParagraph()
    $sel.TypeText('有註腳的句子。')
    $doc.Footnotes.Add($sel.Range, [Type]::Missing, '這是註腳。') | Out-Null
    $sel.EndKey(6) | Out-Null
    $sel.TypeParagraph()
    $eq = $sel.Range
    $eq.Text = 'a^2+b^2=c^2'
    $doc.OMaths.Add($eq) | Out-Null
    $doc.OMaths.Item(1).BuildUp()
    $sel.EndKey(6) | Out-Null
    $sel.TypeParagraph()
    $sel.TypeText('原本的文字。')
    $doc.TrackRevisions = $true
    $sel.TypeText('新增的文字。')
    $del = $doc.Paragraphs.Item($doc.Paragraphs.Count).Range
    $find = $del.Find
    if ($find.Execute('原本的')) { $del.Delete() | Out-Null }
    $doc.TrackRevisions = $false
    $doc.SaveAs2((Join-Path $work 'sample.docx'), 16)    # wdFormatDocumentDefault (.docx)
    $doc.Close($false)
}
finally { $word.Quit(); Release $word }

# ------------------------------------------------------------------ Excel
$excel = New-Object -ComObject Excel.Application
try {
    $excel.Visible = $false
    $excel.DisplayAlerts = $false
    $wb = $excel.Workbooks.Add()
    while ($wb.Worksheets.Count -lt 2) { $wb.Worksheets.Add([Type]::Missing, $wb.Worksheets.Item($wb.Worksheets.Count)) | Out-Null }
    $s1 = $wb.Worksheets.Item(1)
    $s1.Name = '資料'
    $head = @('品名', '數量', '單價', '日期', '小計')
    for ($c = 1; $c -le 5; $c++) { $s1.Cells.Item(1, $c).Value2 = $head[$c - 1] }
    $rows = @(@('筆', 2, 15, '2026-12-01'), @('紙, A4', 500, 0.5, '2026-12-02'), @('墨水', 3, 120, '2026-12-03'))
    for ($r = 0; $r -lt 3; $r++) {
        $row = $r + 2
        $s1.Cells.Item($row, 1).Value2 = $rows[$r][0]
        $s1.Cells.Item($row, 2).Value2 = [double]$rows[$r][1]
        $s1.Cells.Item($row, 3).Value2 = [double]$rows[$r][2]
        $s1.Cells.Item($row, 4).Formula = '=DATE(' + $rows[$r][3].Replace('-', ',') + ')'
        $s1.Cells.Item($row, 4).NumberFormat = 'yyyy-mm-dd'
        $s1.Cells.Item($row, 5).Formula = "=B$row*C$row"
    }
    $s1.Cells.Item(5, 1).Value2 = '合計'
    $s1.Range('A5:D5').Merge()
    $s1.Cells.Item(5, 5).Formula = '=SUM(E2:E4)'
    $s1.Columns.Item(3).Hidden = $true
    $s2 = $wb.Worksheets.Item(2)
    $s2.Name = '第二頁'
    $s2.Cells.Item(1, 1).Value2 = '名稱'
    $s2.Cells.Item(1, 2).Value2 = '說明'
    $s2.Cells.Item(2, 1).Value2 = '甲'
    $s2.Cells.Item(2, 2).Value2 = '第二個工作表'
    $wb.SaveAs((Join-Path $work 'sample.xlsx'), 51)       # xlOpenXMLWorkbook
    $wb.Close($false)
}
finally { $excel.Quit(); Release $excel }

# ------------------------------------------------------------------ PowerPoint
$pp = New-Object -ComObject PowerPoint.Application
try {
    $pres = $pp.Presentations.Add(0)                       # no window
    $s = $pres.Slides.Add(1, 1)                            # ppLayoutTitle
    $s.Shapes.Item(1).TextFrame.TextRange.Text = '簡報標題'
    $s.Shapes.Item(2).TextFrame.TextRange.Text = '副標題文字'
    $s = $pres.Slides.Add(2, 2)                            # ppLayoutText
    $s.Shapes.Item(1).TextFrame.TextRange.Text = '重點'
    $s.Shapes.Item(2).TextFrame.TextRange.Text = "第一點`r第二點`r第三點"
    $s = $pres.Slides.Add(3, 11)                           # ppLayoutTitleOnly
    $s.Shapes.Item(1).TextFrame.TextRange.Text = '表格'
    $t = $s.Shapes.AddTable(3, 2, 50, 150, 400, 120).Table
    $cells = @(@('項目', '數字'), @('甲', '1'), @('乙', '2'))
    for ($r = 1; $r -le 3; $r++) { for ($c = 1; $c -le 2; $c++) { $t.Cell($r, $c).Shape.TextFrame.TextRange.Text = $cells[$r - 1][$c - 1] } }
    $s = $pres.Slides.Add(4, 11)
    $s.Shapes.Item(1).TextFrame.TextRange.Text = '圖片'
    $p = $s.Shapes.AddPicture($png, 0, -1, 100, 150)
    $p.AlternativeText = '綠藍測試圖'
    $s.NotesPage.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text = '講者備忘：記得說明顏色。'
    $pres.SaveAs((Join-Path $work 'sample.pptx'), 24)      # ppSaveAsOpenXMLPresentation
    $pres.Close()
}
finally { $pp.Quit(); Release $pp }

# ------------------------------------------------------------------ copy and list
$manifest = [ordered]@{ schema = 'leaf.office-fixtures/1'; made_with = 'Microsoft Office 16 (Word, Excel, PowerPoint) automation'; files = [ordered]@{} }
foreach ($name in 'sample.docx', 'sample.xlsx', 'sample.pptx') {
    Copy-Item (Join-Path $work $name) (Join-Path $out $name) -Force
    $manifest.files[$name] = (Get-FileHash (Join-Path $out $name) -Algorithm SHA256).Hash.ToLowerInvariant()
}
[IO.File]::WriteAllText((Join-Path $out 'MANIFEST.json'), ($manifest | ConvertTo-Json -Depth 4).Replace("`r`n", "`n") + "`n", (New-Object Text.UTF8Encoding $false))
Remove-Item -Recurse -Force $work     # only the temporary folder this script made
Get-ChildItem $out | Select-Object Name, Length
