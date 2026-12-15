#Requires -Version 5
<#
  make-icon.ps1 - erzeugt src/AutoClicker/Assets/app.ico (echte Windows-ICO).
  Laeuft unter Windows PowerShell 5.1 (System.Drawing). Idempotent: Datei wird
  jedes Mal vollstaendig neu geschrieben. Pfade laufen ueber $PSScriptRoot
  (tools/ liegt im Repo-Root), das aktuelle Verzeichnis ist egal.

  ICO-Aufbau: Header (reserviert=0, Typ=1, Anzahl=4), 4 Verzeichnis-Eintraege
  (je 16 Bytes) fuer 16/32/48/256 px (256 wird als Byte 0 kodiert), danach die
  Bilddaten: 16/32/48 als 32-Bit-DIB (BITMAPINFOHEADER, doppeltes Hoehe-Feld,
  AND-Maske), 256 als PNG (Vista+ Standard).

  Motiv: abgerundeter dunkler Hintergrund #1E1E24 (Ecken transparent),
  Akzentkreis #4F8CFF, weisser Mauszeiger-Pfeil mit drei Klick-Strahlen.
  Aufruf:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
#>

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

# --- Pfade (nur von $PSScriptRoot abhaengig, nicht vom aktuellen Verzeichnis)
$repoRoot = Split-Path -Parent $PSScriptRoot
$outDir   = Join-Path $repoRoot 'src\AutoClicker\Assets'
$outFile  = Join-Path $outDir 'app.ico'
if (-not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

# --- Farben -----------------------------------------------------------------
$colBg     = [System.Drawing.Color]::FromArgb(255, 0x1E, 0x1E, 0x24)   # #1E1E24
$colAccent = [System.Drawing.Color]::FromArgb(255, 0x4F, 0x8C, 0xFF)   # #4F8CFF
$colWhite  = [System.Drawing.Color]::White

# --- Hilfen -----------------------------------------------------------------
function New-RoundedRectPath {
    param([single]$X, [single]$Y, [single]$W, [single]$H, [single]$R)
    $d = $R * 2
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($X, $Y, $d, $d, 180, 90)
    $p.AddArc(($X + $W - $d), $Y, $d, $d, 270, 90)
    $p.AddArc(($X + $W - $d), ($Y + $H - $d), $d, $d, 0, 90)
    $p.AddArc($X, ($Y + $H - $d), $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

# Zeichnet das komplette Motiv fur eine Kantenlaenge $S und liefert die Bitmap.
function New-IconBitmap {
    param([int]$S)
    $bmp = New-Object System.Drawing.Bitmap($S, $S, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode      = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode    = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    try {
        # 1) dunkler Hintergrund mit abgerundeten Ecken (Rest transparent)
        $m  = [single]([math]::Round($S * 0.02))
        $w  = [single]($S - 2 * $m)
        $r  = [single][math]::Max(2.0, $S * 0.22)
        $bg = New-RoundedRectPath $m $m $w $w $r
        $br = New-Object System.Drawing.SolidBrush($colBg)
        $g.FillPath($br, $bg)
        $br.Dispose(); $bg.Dispose()

        # 2) Akzentkreis, mittig
        $c  = [single]($S / 2.0)
        $R  = [single]($S * 0.30)
        $ba = New-Object System.Drawing.SolidBrush($colAccent)
        $g.FillEllipse($ba, ($c - $R), ($c - $R), ($R * 2), ($R * 2))
        $ba.Dispose()

        # 3) weisser Mauszeiger-Pfeil (klassische 7-Punkt-Form, Spitze links oben)
        $u  = [single]($S * 0.40)              # Pfeil-Skalierung
        $tx = [single]($c - 0.10 * $S)         # Spitze
        $ty = [single]($c - 0.15 * $S)
        $pts = @(
            @(0.00, 0.00), @(0.00, 0.90), @(0.21, 0.68), @(0.37, 1.00),
            @(0.47, 0.95), @(0.32, 0.63), @(0.58, 0.63)
        )
        $poly = New-Object 'System.Drawing.PointF[]' $pts.Count
        for ($i = 0; $i -lt $pts.Count; $i++) {
            $poly[$i] = New-Object System.Drawing.PointF(
                [single]($tx + $u * $pts[$i][0]),
                [single]($ty + $u * $pts[$i][1]))
        }
        $bw2 = New-Object System.Drawing.SolidBrush($colWhite)
        $g.FillPolygon($bw2, $poly)
        $bw2.Dispose()

        # 4) drei Klick-Strahlen von der Spitze weg (links / oben-links / oben)
        $pen = New-Object System.Drawing.Pen($colWhite, [single][math]::Max(1.5, $S * 0.045))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap   = [System.Drawing.Drawing2D.LineCap]::Round
        $d0 = [single]($S * 0.065)
        $d1 = [single]($S * 0.135)
        foreach ($deg in @(183, 225, 267)) {
            $rad = $deg * [math]::PI / 180.0
            $dx  = [single][math]::Cos($rad)
            $dy  = [single][math]::Sin($rad)
            $g.DrawLine($pen, ($tx + $d0 * $dx), ($ty + $d0 * $dy),
                             ($tx + $d1 * $dx), ($ty + $d1 * $dy))
        }
        $pen.Dispose()
    }
    finally {
        $g.Dispose()
    }
    $bmp
}

# Bild (32 bpp ARGB) als ICO-typischer DIB-Block: BITMAPINFOHEADER mit
# doppeltem Hoehe-Feld (Bild + AND-Maske), Pixel bottom-up (BGRA), AND-Maske
# 1 Bit/Pixel mit Nullen (Transparenz kommt aus dem Alpha-Kanal), Zeilen
# je auf 4 Byte aufgefuellt.
function Get-DibBytes {
    param([System.Drawing.Bitmap]$Bmp)
    $s = $Bmp.Width
    $rect  = New-Object System.Drawing.Rectangle(0, 0, $s, $s)
    $flags = [System.Drawing.Imaging.ImageLockMode]::ReadOnly
    $data  = $Bmp.LockBits($rect, $flags, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $ms = $null; $bw = $null
    try {
        $ms = New-Object System.IO.MemoryStream
        $bw = New-Object System.IO.BinaryWriter($ms)
        $bw.Write([int32]40)            # Groesse des BITMAPINFOHEADER
        $bw.Write([int32]$s)            # Breite
        $bw.Write([int32]($s * 2))      # doppelte Hoehe (Bild + Maske)
        $bw.Write([int16]1)             # Ebenen
        $bw.Write([int16]32)            # Bit pro Pixel
        $bw.Write([int32]0)             # BI_RGB
        $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([int32]0)
        $bw.Write([int32]0); $bw.Write([int32]0)
        $row = New-Object 'byte[]' $data.Stride
        for ($y = $s - 1; $y -ge 0; $y--) {
            [System.Runtime.InteropServices.Marshal]::Copy(
                [IntPtr]::Add($data.Scan0, $y * $data.Stride), $row, 0, $data.Stride)
            $bw.Write($row, 0, $s * 4)  # nur die Bildspalten, ohne Zeilenpolster
        }
        $maskRowBytes = [int][math]::Ceiling($s / 32.0) * 4
        $maskRow = New-Object 'byte[]' $maskRowBytes
        for ($y = 0; $y -lt $s; $y++) { $bw.Write($maskRow, 0, $maskRowBytes) }
        $bw.Flush()
        return ,$ms.ToArray()
    }
    finally {
        if ($bw) { $bw.Dispose() }
        if ($ms) { $ms.Dispose() }
        $Bmp.UnlockBits($data)
    }
}

function Get-PngBytes {
    param([System.Drawing.Bitmap]$Bmp)
    $ms = New-Object System.IO.MemoryStream
    try {
        $Bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$ms.ToArray()
    }
    finally { $ms.Dispose() }
}

# --- Bitmaps erzeugen --------------------------------------------------------
$sizes  = @(16, 32, 48, 256)
$images = New-Object 'System.Collections.Generic.List[object]'
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    try {
        if ($s -ge 256) { $bytes = Get-PngBytes $bmp } else { $bytes = Get-DibBytes $bmp }
    }
    finally { $bmp.Dispose() }
    $images.Add(@{ Size = $s; Bytes = $bytes })
}

# --- ICO-Datei zusammenbauen --------------------------------------------------
# Header 6 Bytes (0, Typ 1, Anzahl); Eintrag 16 Bytes: Breite, Hoehe, Palette,
# reserviert, Ebenen(u16), Bit/Pixel(u16), Laenge(u32), Offset(u32).
# Alle Werte little-endian (BinaryWriter-Standard). Breite/Hoehe: 256 -> Byte 0.
$ms  = New-Object System.IO.MemoryStream
$bw  = New-Object System.IO.BinaryWriter($ms)
try {
    $bw.Write([uint16]0)                  # reserviert
    $bw.Write([uint16]1)                  # Typ: 1 = Icon
    $bw.Write([uint16]$images.Count)      # Anzahl Eintraege
    $offset = 6 + 16 * $images.Count
    foreach ($img in $images) {
        $dim = [byte]($img.Size % 256)    # 256 -> 0
        $bw.Write($dim)                   # Breite
        $bw.Write($dim)                   # Hoehe (256 -> 0)
        $bw.Write([byte]0)                # Farben der Palette (historisch)
        $bw.Write([byte]0)                # reserviert
        $bw.Write([uint16]1)              # Ebenen
        $bw.Write([uint16]32)             # Bit pro Pixel
        $bw.Write([uint32]$img.Bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $img.Bytes.Length
    }
    foreach ($img in $images) { $bw.Write($img.Bytes) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($outFile, $ms.ToArray())
}
finally {
    $bw.Dispose(); $ms.Dispose()
}

$item = Get-Item -LiteralPath $outFile
Write-Host ("Icon geschrieben: {0}" -f $item.FullName)
Write-Host ("Groessen: {0} | Dateigroesse: {1} Bytes" -f ($sizes -join ', '), $item.Length)
