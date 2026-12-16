# Synthetic decoder fixtures only. Never touch the working art, installation or source tree.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
$base = Join-Path $PSScriptRoot ("obj\import-" + [Guid]::NewGuid().ToString('N'))
foreach ($name in 'tools','docs','incoming') {
    $null = New-Item -ItemType Directory -Path (Join-Path $base $name) -Force
}
$script = Join-Path $base 'tools\Import-CardArt.ps1'
$incoming = Join-Path $base 'incoming'
$approved = Join-Path $base 'artifacts\reviewed-cards'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\tools\Import-CardArt.ps1') -Destination $script
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\docs\CARD_ART.json') -Destination (Join-Path $base 'docs')

function Fixture([string]$name, [int]$scale, [byte]$first, [switch]$Transparent, [int]$widthDelta = 0) {
    $width = 504 * $scale + $widthDelta
    $height = 380 * $scale
    $format = if ($Transparent) { [Windows.Media.PixelFormats]::Bgra32 } else { [Windows.Media.PixelFormats]::Bgr24 }
    $stride = [int]($width * $format.BitsPerPixel / 8)
    $buffer = [byte[]]::new($stride * $height)
    $buffer[0] = $first
    $source = [Windows.Media.Imaging.BitmapSource]::Create($width, $height, 96, 96, $format, $null, $buffer, $stride)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($source))
    # WPF adds pHYs and gAMA. Keep only the chunks specified in ART-02.
    $bufferStream = [IO.MemoryStream]::new()
    try { $encoder.Save($bufferStream); $bytes = $bufferStream.ToArray() } finally { $bufferStream.Dispose() }
    $stream = [IO.File]::Create((Join-Path $incoming $name))
    try {
        $stream.Write($bytes, 0, 8)
        $offset = 8
        while ($offset -lt $bytes.Length) {
            $size = 12 + [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, $offset))
            $type = [Text.Encoding]::ASCII.GetString($bytes, ($offset + 4), 4)
            if ($type -cnotin 'gAMA','pHYs') { $stream.Write($bytes, $offset, $size) }
            $offset += $size
        }
    } finally { $stream.Dispose() }
}
function MustReject([string[]]$names, [string]$pattern) {
    try { $null = & $script -Source $incoming -Only $names -Apply }
    catch { if ($_.Exception.Message -match $pattern) { return } else { throw } }
    throw "Unexpected import: $names"
}
Fixture 'Rage.png' 1 41
Fixture 'Wall.png' 2 42
Fixture 'Prepare.png' 1 43 -Transparent
Fixture 'Stamp.png' 1 44 -widthDelta 1
Fixture 'brake.png' 1 45
Copy-Item -LiteralPath (Join-Path $incoming 'Rage.png') -Destination (Join-Path $incoming 'Charge.png')
$check = @(& $script -Source $incoming -Only Rage,Wall)
if ($check.Count -ne 2 -or (Test-Path -LiteralPath $approved)) { throw 'Dry run changed files' }
MustReject @('Rage','Prepare') 'Transparent pixel'
MustReject @('Rage','Charge') 'Duplicate'
MustReject @('Stamp') 'Expected non-interlaced'
MustReject @('brake') 'Unexpected file'
MustReject @('Dream') 'Unknown or missing'
$broken = [IO.File]::ReadAllBytes((Join-Path $incoming 'Wall.png'))
$broken[29] = $broken[29] -bxor 1
[IO.File]::WriteAllBytes((Join-Path $incoming 'Dream.png'), $broken)
MustReject @('Dream') 'Bad PNG CRC32'
if (Test-Path -LiteralPath $approved) { throw 'Partial import on validation failure' }
$applied = @(& $script -Source $incoming -Only Rage,Wall -Apply)
if ($applied.Count -ne 2 -or (Test-Path -LiteralPath (Join-Path $base 'art\cards'))) { throw 'Preview isolation' }
$public = @(& $script -Source $incoming -Only Wall -Apply -ApprovedForRelease)
if ($public.Count -ne 1 -or !(Test-Path -LiteralPath (Join-Path $base 'art\cards\Wall.png'))) { throw 'Public opt-in' }
foreach ($row in $applied) {
    if ((Get-FileHash -LiteralPath (Join-Path $approved $row.Name)).Hash -ne $row.SHA256) { throw 'Content changed' }
}
if (@(& $script -Source $incoming -Only Rage,Wall -Apply).Count -ne 0) { throw 'Repeated import' }
Fixture 'Rage.png' 1 93
MustReject @('Rage') 'Refusing to replace'
if ((Get-FileHash -LiteralPath (Join-Path $approved 'Rage.png')).Hash -ne ($check | Where-Object Name -eq 'Rage.png').SHA256) { throw 'Overwrite' }
Write-Host 'PASS  dry run, PNG decoding, sizes, opacity, ID case, missing, duplicate, atomic validation, copy and no overwrite'
