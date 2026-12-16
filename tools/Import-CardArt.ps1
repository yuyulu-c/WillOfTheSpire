# Windows PowerShell 5.1 or PowerShell 7 on Windows. Read-only unless -Apply is given.
[CmdletBinding()]
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\..\WillOfTheSpire-Art\art\cards'),
    [string[]]$Only,
    [switch]$Apply,
    [switch]$ApprovedForRelease
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
$root = Split-Path -Parent $PSScriptRoot
$catalog = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'docs\CARD_ART.json') | ConvertFrom-Json
$ids = @($catalog.batches.cards.id)
if ($ids.Count -ne 48 -or ($ids | Sort-Object -Unique).Count -ne $ids.Count) { throw 'Invalid catalog' }
$folderRoot = if ($ApprovedForRelease) { 'art' } else { 'artifacts' }
$dest = Join-Path $root $(if ($ApprovedForRelease) { 'art\cards' } else { 'artifacts\reviewed-cards' })
if ($Apply -and !$Only) { throw 'Select the reviewed portraits explicitly with -Only.' }
$sourceDir = Get-Item -Force -LiteralPath $Source
if (!$sourceDir.PSIsContainer -or ($sourceDir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'A regular source directory is required.'
}
foreach ($folder in (Join-Path $root $folderRoot), $dest) {
    if ((Test-Path -LiteralPath $folder) -and
        ((Get-Item -Force -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected directory link: $folder"
    }
}

# WPF decodes pixels but does not reliably reject bad ancillary CRCs.
if (!('WillOfTheSpire.ArtCrc' -as [type])) {
    Add-Type -TypeDefinition @'
namespace WillOfTheSpire {
    public static class ArtCrc {
        private static readonly uint[] table = MakeTable();
        private static uint[] MakeTable() {
            var t = new uint[256];
            for (uint i = 0; i < t.Length; i++) {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) == 0 ? c >> 1 : (c >> 1) ^ 0xedb88320u;
                t[i] = c;
            }
            return t;
        }
        public static uint Compute(byte[] data, int start, int count) {
            uint value = 0xffffffffu;
            for (int i = start; i < start + count; i++)
                value = table[(value ^ data[i]) & 255] ^ (value >> 8);
            return ~value;
        }
    }
}
'@
}

function Check-Png([IO.FileInfo]$file) {
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.Length -lt 45 -or $file.Length -gt $catalog.maxBytes) { throw "Invalid size or link: $file" }
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    if ($bytes.Length -ne $file.Length -or
        [BitConverter]::ToString($bytes, 0, 16) -cne '89-50-4E-47-0D-0A-1A-0A-00-00-00-0D-49-48-44-52') {
        throw "Invalid PNG header: $file"
    }
    $width = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 16))
    $height = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 20))
    if (!(($width -eq 504 -and $height -eq 380) -or ($width -eq 1008 -and $height -eq 760)) -or
        $bytes[24] -ne 8 -or $bytes[25] -notin 2,6 -or $bytes[26] -or $bytes[27] -or $bytes[28]) {
        throw "Expected non-interlaced 8-bit RGB(A) 504x380 or 1008x760: $file"
    }
    $end = $false
    $offset = 8
    $srgb = $false
    $data = $false
    while ($offset + 12 -le $bytes.Length) {
        $length = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, $offset))
        $type = [Text.Encoding]::ASCII.GetString($bytes, ($offset + 4), 4)
        if ($length -lt 0 -or $length -gt $bytes.Length - $offset - 12 -or
            $type -cnotin 'IHDR','sRGB','IDAT','IEND' -or ($type -ceq 'IHDR' -and $offset -ne 8)) {
            throw "Unsupported or malformed PNG chunk ($type): $file"
        }
        $crc = [WillOfTheSpire.ArtCrc]::Compute($bytes, ($offset + 4), ($length + 4))
        $expected = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, ($offset + $length + 8)))
        if ($crc -ne ($expected -band 4294967295L)) { throw "Bad PNG CRC32 ($type): $file" }
        if ($type -ceq 'sRGB') {
            if ($srgb -or $data -or $length -ne 1 -or $bytes[$offset+8] -gt 3) { throw "Bad sRGB: $file" }
            $srgb = $true
        }
        if ($type -ceq 'IDAT') { $data = $true }
        $offset += $length + 12
        if ($type -ceq 'IEND') {
            $end = $length -eq 0 -and $offset -eq $bytes.Length
            break
        }
    }
    if (!$end -or !$srgb -or !$data) { throw "Expected complete sRGB PNG: $file" }

    $stream = [IO.MemoryStream]::new($bytes, $false)
    try {
        $png = [Windows.Media.Imaging.PngBitmapDecoder]::new($stream,
            [Windows.Media.Imaging.BitmapCreateOptions]::IgnoreColorProfile, [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
        $bitmap = [Windows.Media.Imaging.FormatConvertedBitmap]::new($png.Frames[0], [Windows.Media.PixelFormats]::Bgra32, $null, 0)
        $pixels = [byte[]]::new($width * $height * 4)
        $bitmap.CopyPixels($pixels, ($width * 4), 0)
        if ($bytes[25] -eq 6) {
            for ($i = 3; $i -lt $pixels.Length; $i += 4) {
                if ($pixels[$i] -ne 255) { throw "Transparent pixel: $file" }
            }
        }
        $stream.Position = 0
        $sha = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash
        return [pscustomobject]@{ Name=$file.Name; Pixels="$width x $height"; SHA256=$sha; Bytes=$bytes }
    } finally { $stream.Dispose() }
}

# Check the whole selection before copying anything. Preserve previously approved files.
$existing = @{}
$hashes = @{}
if (Test-Path -LiteralPath $dest) {
    foreach ($item in Get-ChildItem -LiteralPath $dest -Force) {
        if ($item.PSIsContainer -or $item.BaseName -cnotin $ids -or $item.Extension -cne '.png') { throw "Unexpected file: $item" }
        $old = Check-Png $item
        if ($hashes.ContainsKey($old.SHA256)) { throw "Duplicate portrait: $item" }
        $hashes[$old.SHA256] = $old.Name
        $existing[$old.Name] = $old.SHA256
    }
}

$pending = @()
foreach ($item in Get-ChildItem -Force -LiteralPath $sourceDir.FullName) {
    if ($Only -and $item.BaseName -cnotin $Only) { continue }
    if ($item.PSIsContainer -or $item.BaseName -cnotin $ids -or $item.Extension -cne '.png') { throw "Unexpected file: $item" }
    $art = Check-Png $item
    if ($existing.ContainsKey($art.Name)) {
        if ($existing[$art.Name] -ne $art.SHA256) { throw "Refusing to replace $($art.Name)" }
        Write-Host "Unchanged: $($art.Name)"
        continue
    }
    if ($hashes.ContainsKey($art.SHA256)) { throw "Duplicate: $($art.Name) and $($hashes[$art.SHA256])" }
    $hashes[$art.SHA256] = $art.Name
    $pending += $art
}
foreach ($id in $Only) {
    if ($id -cnotin $ids -or "$id.png" -cnotin $hashes.Values) { throw "Unknown or missing card: $id" }
    if (!(Test-Path -LiteralPath (Join-Path $sourceDir.FullName "$id.png") -PathType Leaf)) { throw "Missing source: $id" }
}
foreach ($art in $pending) {
    if ($Apply) {
        $null = [IO.Directory]::CreateDirectory($dest)
        $output = [IO.File]::Open((Join-Path $dest $art.Name), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $output.Write($art.Bytes, 0, $art.Bytes.Length) } finally { $output.Dispose() }
    }
    $art | Select-Object Name,Pixels,SHA256
}
Write-Host "Apply=$Apply  Release=$ApprovedForRelease  New=$($pending.Count)  Existing=$($existing.Count)  Catalog=$($ids.Count)"
