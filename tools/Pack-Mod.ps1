# Package only the manifest, mod assembly and explicitly imported portraits.
[CmdletBinding()]
param(
    [switch]$LocalPreview,
    [string]$Suffix = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'artifacts'
$build = Join-Path $output 'Release\WillOfTheSpire'
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $build 'WillOfTheSpire.json') | ConvertFrom-Json
$id = 'WillOfTheSpire'
$dll = Join-Path $build "$id.dll"
$version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3)
if ($manifest.id -cne $id -or $manifest.version -cne $version) { throw 'Incompatible assembly and manifest' }
if ($Suffix -and $Suffix -cnotmatch '^[a-zA-Z0-9_-]+$') { throw 'Invalid archive suffix' }
$package = "$id-$version"
if ($LocalPreview) { $package += '-local-preview' }
if ($Suffix) { $package += "-$Suffix" }
$target = Join-Path $output "$package.zip"
if (Test-Path -LiteralPath $target) { throw "Archive exists. Use -Suffix to retain both: $target" }
$files = [ordered]@{ 'WillOfTheSpire.dll'=$dll; 'WillOfTheSpire.json'=(Join-Path $build 'WillOfTheSpire.json') }
$published = Join-Path $root 'art\cards'
$local = Join-Path $output 'reviewed-cards'
if (Test-Path -LiteralPath $published) {
    $null = & (Join-Path $PSScriptRoot 'Import-CardArt.ps1') -Source $published -ApprovedForRelease
    foreach ($file in Get-ChildItem -File -LiteralPath $published) { $files["art/cards/$($file.Name)"] = $file.FullName }
}
if ($LocalPreview) {
    $null = & (Join-Path $PSScriptRoot 'Import-CardArt.ps1') -Source $local
    $previews = @(Get-ChildItem -File -LiteralPath $local)
    if (!$previews.Count) { throw 'No imported preview portraits' }
    foreach ($file in $previews) { $files["art/cards/$($file.Name)"] = $file.FullName }
}
$zip = [IO.Compression.ZipFile]::Open($target, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $files.GetEnumerator()) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entry.Value, "$id/$($entry.Key)")
    }
} finally { $zip.Dispose() }
$read = [IO.Compression.ZipFile]::OpenRead($target)
try {
    if ($read.Entries.Count -ne $files.Count) { throw 'Unexpected archive size' }
    foreach ($entry in $files.GetEnumerator()) {
        $stream = $read.GetEntry("$id/$($entry.Key)").Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $entry.Value).Hash) {
                throw "Hash mismatch: $($entry.Key)"
            }
        } finally { $stream.Dispose() }
    }
} finally { $read.Dispose() }
Write-Host "Verified $($files.Count) entries: $target"
Get-FileHash -LiteralPath $target
