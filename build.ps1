# Builds Raqib.exe with the C# compiler that comes with Windows. Nothing to install.
#   powershell -ExecutionPolicy Bypass -File build.ps1          builds
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Check   builds, then runs the checks that need no rights
param([switch]$Check)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot 'build'
$null = New-Item -ItemType Directory -Force $out

# The icon: three rising bars, as on the phone.
function New-Logo([int]$size) {
    $b = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $s = $size / 48.0
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $r = 22 * $s
    $e = $size - $r
    $p.AddArc(0, 0, $r, $r, 180, 90); $p.AddArc($e, 0, $r, $r, 270, 90)
    $p.AddArc($e, $e, $r, $r, 0, 90); $p.AddArc(0, $e, $r, $r, 90, 90); $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(23, 92, 82))), $p)
    $lime = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(215, 242, 107))
    foreach ($bar in @(@(10, 25, 12), @(20.5, 18, 19), @(31, 11, 26))) {
        $g.FillRectangle($lime, [single]($bar[0] * $s), [single]($bar[1] * $s), [single](7 * $s), [single]($bar[2] * $s))
    }
    $g.Dispose()
    $m = New-Object IO.MemoryStream
    $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    , $m.ToArray()
}
[IO.File]::WriteAllBytes("$out\logo.png", (New-Logo 96))
$sizes = 16, 20, 24, 32, 48, 256
$pngs = $sizes | ForEach-Object { , (New-Logo $_) }
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$out\logo.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)
    $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
$pngs | ForEach-Object { $w.Write([byte[]]$_) }
$w.Close()

# WPF finds packed fonts only in a resource set of this name.
$res = New-Object Resources.ResourceWriter "$out\Raqib.g.resources"
foreach ($f in 'PlexArabic-Regular.ttf', 'PlexArabic-Bold.ttf') {
    $res.AddResource("fonts/$($f.ToLower())", (New-Object IO.MemoryStream (, [IO.File]::ReadAllBytes("$PSScriptRoot\assets\$f"))), $false)
}
$res.Close()

$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$meta = "$env:WINDIR\System32\WinMetadata"
$src = 'App', 'Check', 'Controls', 'Firewall', 'Guard', 'History', 'Paths', 'Recorder' | ForEach-Object { "$PSScriptRoot\src\$_.cs" }
& "$net\csc.exe" -nologo -target:winexe -platform:x64 -optimize+ -codepage:65001 "-out:$out\Raqib.exe" `
    "-win32icon:$out\logo.ico" "-win32manifest:$PSScriptRoot\src\app.manifest" `
    "-resource:$out\Raqib.g.resources,Raqib.g.resources" "-resource:$PSScriptRoot\src\Main.xaml,Main.xaml" `
    "-resource:$out\logo.png,logo.png" "-resource:$out\logo.ico,logo.ico" `
    "-r:$net\WPF\PresentationFramework.dll" "-r:$net\WPF\PresentationCore.dll" "-r:$net\WPF\WindowsBase.dll" `
    "-r:$net\System.Xaml.dll" "-r:$net\System.Xml.Linq.dll" "-r:$net\System.Runtime.dll" `
    "-r:$meta\Windows.Networking.winmd" "-r:$meta\Windows.Foundation.winmd" $src
if ($LASTEXITCODE) { throw 'build failed' }
& "$net\csc.exe" -nologo -platform:x64 "-out:$out\probe.exe" "$PSScriptRoot\src\probe.cs"
if ($LASTEXITCODE) { throw 'probe build failed' }
if ($Check) {
    $p = Start-Process "$out\Raqib.exe" -ArgumentList '--check', 'rules', "`"$out\rules.txt`"" -Wait -PassThru
    Get-Content "$out\rules.txt" -Encoding UTF8
    if ($p.ExitCode) { throw 'checks failed' }
}
Copy-Item "$out\Raqib.exe" "$PSScriptRoot\Raqib.exe" -Force
