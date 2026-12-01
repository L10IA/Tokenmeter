# Compila Tokenmeter.exe con el compilador de .NET Framework que ya trae Windows (no hay que instalar nada).
# Uso:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Shortcut]
#       -Shortcut crea además un acceso directo en el escritorio.
param([switch]$Shortcut)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $here 'src\Tokenmeter.cs'
$ico  = Join-Path $here 'src\tokenmeter.ico'
$exe  = Join-Path $here 'Tokenmeter.exe'
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $src)) { throw "Falta $src" }
if (-not (Test-Path $csc)) { throw "No se encontró el compilador de .NET Framework 4 ($csc)" }

# Icono: medidor sobre fondo oscuro redondeado; el arco pasa del naranja (Claude) al verde (Codex).
Add-Type -AssemblyName System.Drawing
function New-GaugePng([int]$s) {
    $C = [System.Drawing.Color]
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'

    # Fondo: cuadrado redondeado con degradado vertical.
    $m = [Math]::Max(0.5, $s * 0.03); $side = $s - 2 * $m; $rad = $side * 0.24; $d = 2 * $rad
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc([float]$m, [float]$m, [float]$d, [float]$d, 180, 90)
    $tile.AddArc([float]($m + $side - $d), [float]$m, [float]$d, [float]$d, 270, 90)
    $tile.AddArc([float]($m + $side - $d), [float]($m + $side - $d), [float]$d, [float]$d, 0, 90)
    $tile.AddArc([float]$m, [float]($m + $side - $d), [float]$d, [float]$d, 90, 90)
    $tile.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s), $C::FromArgb(255, 40, 45, 57), $C::FromArgb(255, 16, 18, 23)
    $g.FillPath($bg, $tile)
    if ($s -ge 32) {
        $edge = New-Object System.Drawing.Pen ($C::FromArgb(255, 58, 64, 78)), ([float]([Math]::Max(1.0, $s / 128)))
        $g.DrawPath($edge, $tile); $edge.Dispose()
    }

    # Arco del medidor.
    $cx = $s / 2; $cy = $s * 0.54; $r = $s * 0.29; $w = [Math]::Max(2.2, $s * 0.105)
    $rc = New-Object System.Drawing.RectangleF ([float]($cx - $r)), ([float]($cy - $r)), ([float](2 * $r)), ([float](2 * $r))
    $track = New-Object System.Drawing.Pen ($C::FromArgb(255, 58, 63, 77)), ([float]$w)
    $track.StartCap = 'Round'; $track.EndCap = 'Round'
    $g.DrawArc($track, $rc, 135, 270)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF ([float]($cx - $r - $w)), 0), (New-Object System.Drawing.PointF ([float]($cx + $r + $w)), 0), $C::FromArgb(255, 226, 120, 84), $C::FromArgb(255, 76, 200, 162)
    $val = New-Object System.Drawing.Pen $grad, ([float]$w)
    $val.StartCap = 'Round'; $val.EndCap = 'Round'
    $sweep = 205
    $g.DrawArc($val, $rc, 135, $sweep)

    # Marcas dentro del arco (solo en tamaños grandes).
    if ($s -ge 48) {
        $tick = New-Object System.Drawing.Pen ($C::FromArgb(150, 160, 166, 182)), ([float]([Math]::Max(1.0, $s * 0.016)))
        $tick.StartCap = 'Round'; $tick.EndCap = 'Round'
        for ($i = 0; $i -le 6; $i++) {
            $a = (135 + $i * 45) * [Math]::PI / 180
            $r1 = $r - $w * 1.05; $r2 = $r - $w * 0.70
            $g.DrawLine($tick, [float]($cx + [Math]::Cos($a) * $r1), [float]($cy + [Math]::Sin($a) * $r1), [float]($cx + [Math]::Cos($a) * $r2), [float]($cy + [Math]::Sin($a) * $r2))
        }
        $tick.Dispose()
    }

    # Aguja y eje.
    $a = (135 + $sweep) * [Math]::PI / 180; $len = $r * 0.80
    $white = $C::FromArgb(255, 240, 242, 247)
    $needle = New-Object System.Drawing.Pen $white, ([float]([Math]::Max(1.4, $s * 0.055)))
    $needle.StartCap = 'Round'; $needle.EndCap = 'Round'
    $g.DrawLine($needle, [float]$cx, [float]$cy, [float]($cx + [Math]::Cos($a) * $len), [float]($cy + [Math]::Sin($a) * $len))
    $hub = [Math]::Max(1.6, $s * 0.075)
    $wb = New-Object System.Drawing.SolidBrush $white
    $g.FillEllipse($wb, [float]($cx - $hub), [float]($cy - $hub), [float](2 * $hub), [float](2 * $hub))
    if ($s -ge 32) {
        $dot = $hub * 0.45; $db = New-Object System.Drawing.SolidBrush ($C::FromArgb(255, 24, 27, 34))
        $g.FillEllipse($db, [float]($cx - $dot), [float]($cy - $dot), [float](2 * $dot), [float](2 * $dot)); $db.Dispose()
    }

    $g.Dispose(); $bg.Dispose(); $tile.Dispose(); $track.Dispose(); $grad.Dispose(); $val.Dispose(); $needle.Dispose(); $wb.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = @(); foreach ($s in $sizes) { $pngs += ,(New-GaugePng $s) }
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = $pngs[$i]; $dim = [byte]($sizes[$i] % 256)
    $bw.Write($dim); $bw.Write($dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
[System.IO.File]::WriteAllBytes($ico, $out.ToArray())

# Si este Tokenmeter.exe está abierto, cerrarlo para poder reemplazarlo (solo este, no otras copias).
Get-Process Tokenmeter -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Start-Sleep -Milliseconds 300

& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exe" "/win32icon:$ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $here 'src\*.cs')
if ($LASTEXITCODE -ne 0) { throw "La compilación falló" }

# Menos memoria: GC de estación de trabajo sin hilo en segundo plano.
@'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.7.2"/></startup>
  <runtime>
    <gcConcurrent enabled="false"/>
    <AppContextSwitchOverrides value="Switch.System.IO.UseLegacyPathHandling=false;Switch.System.IO.BlockLongPaths=false"/>
  </runtime>
</configuration>
'@ | Set-Content -Encoding UTF8 (Join-Path $here 'Tokenmeter.exe.config')
Write-Host "Listo: $exe"

if ($Shortcut) {
    $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Tokenmeter.lnk'
    $sc = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
    $sc.TargetPath = $exe; $sc.WorkingDirectory = $here; $sc.IconLocation = "$exe,0"
    $sc.Description = 'Tokenmeter'
    $sc.Save()
    Write-Host "Acceso directo: $lnk"
}
