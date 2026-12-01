# Compila Tokenmeter.exe con el compilador de .NET Framework que ya trae Windows (no hay que instalar nada).
# Uso:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $here 'src\Tokenmeter.cs'
$ico  = Join-Path $here 'src\tokenmeter.ico'
$exe  = Join-Path $here 'Tokenmeter.exe'
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $src)) { throw "Falta $src" }
if (-not (Test-Path $csc)) { throw "No se encontró el compilador de .NET Framework 4 ($csc)" }

# Icono: un medidor en arco, en varios tamaños (PNG dentro de ICO).
Add-Type -AssemblyName System.Drawing
function New-GaugePng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $w = [Math]::Max(2.0, $s * 0.14); $m = $w / 2 + $s * 0.06
    $rc = New-Object System.Drawing.RectangleF ([float]$m), ([float]$m), ([float]($s - 2 * $m)), ([float]($s - 2 * $m))
    $track = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 60, 66, 80)), ([float]$w)
    $track.StartCap = 'Round'; $track.EndCap = 'Round'
    $g.DrawArc($track, $rc, 135, 270)
    $val = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 76, 194, 160)), ([float]$w)
    $val.StartCap = 'Round'; $val.EndCap = 'Round'
    $g.DrawArc($val, $rc, 135, 190)
    $c = $s / 2; $len = $s * 0.30; $a = (135 + 190) * [Math]::PI / 180
    $needle = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 232, 234, 240)), ([float]([Math]::Max(1.5, $s * 0.07)))
    $needle.StartCap = 'Round'; $needle.EndCap = 'Round'
    $g.DrawLine($needle, [float]$c, [float]$c, [float]($c + [Math]::Cos($a) * $len), [float]($c + [Math]::Sin($a) * $len))
    $g.Dispose(); $track.Dispose(); $val.Dispose(); $needle.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}
$sizes = 16, 24, 32, 48, 256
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

# Si Tokenmeter está abierto, cerrarlo para poder reemplazar el .exe.
Get-Process Tokenmeter -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exe" "/win32icon:$ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "$src"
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
