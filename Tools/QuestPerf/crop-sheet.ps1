param([string]$log, [string]$out, [string[]]$rows, [string[]]$cols, [string[]]$captions, [int]$cell = 480,
      [int[]]$crop = @(0, 0, 0, 0))
# One row per spot, one column per step; each cell is <log>.<row>-<col>.jpg, cropped to
# crop = x, y, width, height (all 0: the whole image). captions: "row-col=text" pairs.
Add-Type -AssemblyName System.Drawing
$caption = @{}
foreach ($c in $captions) { $i = $c.IndexOf('='); if ($i -gt 0) { $caption[$c.Substring(0, $i)] = $c.Substring($i + 1) } }
$first = [System.Drawing.Image]::FromFile("$log.$($rows[0])-$($cols[0]).jpg")
if ($crop[2] -eq 0) { $crop = @(0, 0, $first.Width, $first.Height) }
$first.Dispose()
$h = [int]($cell * $crop[3] / $crop[2])
$label = 26
$sheet = New-Object System.Drawing.Bitmap ($cell * $cols.Count), (($h + $label) * $rows.Count)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear([System.Drawing.Color]::Black)
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$font = New-Object System.Drawing.Font 'Segoe UI', 11, ([System.Drawing.FontStyle]::Bold)
$src = New-Object System.Drawing.Rectangle $crop[0], $crop[1], $crop[2], $crop[3]
for ($r = 0; $r -lt $rows.Count; $r++) {
  for ($c = 0; $c -lt $cols.Count; $c++) {
    $name = "$($rows[$r])-$($cols[$c])"
    $text = if ($caption.ContainsKey($name)) { $caption[$name] } else { $name }
    $x = $c * $cell; $y = $r * ($h + $label)
    $g.DrawString($text, $font, [System.Drawing.Brushes]::White, $x + 6, $y + 3)
    $file = "$log.$name.jpg"
    if (Test-Path $file) {
      $img = [System.Drawing.Image]::FromFile($file)
      $dst = New-Object System.Drawing.Rectangle $x, ($y + $label), $cell, $h
      $g.DrawImage($img, $dst, $src, [System.Drawing.GraphicsUnit]::Pixel)
      $img.Dispose()
    }
  }
}
$g.Dispose()
$codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$params = New-Object System.Drawing.Imaging.EncoderParameters 1
$params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 88L
$sheet.Save($out, $codec, $params)
$sheet.Dispose()
"saved $out"
