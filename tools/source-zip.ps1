<#
.SYNOPSIS
  Creates a source-only ZIP of the project (no binaries, build output, logs, scans or databases).

.DESCRIPTION
  Copies the Scanify source tree into a temporary staging folder named Scanify-Source,
  excluding bin/, obj/, publish/, artifacts/, .vs/, archives, logs, databases, PDFs and
  binaries (including the standalone Scanify.exe), then zips it into .\dist\. The
  archive contents are listed and checked for excluded paths before the script reports
  success.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\source-zip.ps1
#>
$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$distDir = Join-Path $projectRoot 'dist'
$zipPath = Join-Path $distDir "Scanify-Source-$stamp.zip"
$stage = Join-Path ([IO.Path]::GetTempPath()) "scanify-source-$stamp"
$top = Join-Path $stage 'Scanify-Source'

$excludeDirs = @('bin', 'obj', 'publish', 'artifacts', '.vs', '.vscode', '.idea', 'dist', 'TestResults', 'node_modules')
$excludeFiles = @('*.user', '*.suo', '*.log', '*.sqlite', '*.sqlite-shm', '*.sqlite-wal', '*.db', '*.pdf', '*.zip', '*.exe', '*.dll', '*.pdb', '*.msi', '*.msix', '*.nupkg', 'Thumbs.db', 'Desktop.ini')

New-Item -ItemType Directory -Force -Path $top | Out-Null

function Copy-SourceTree([string]$From, [string]$To) {
  New-Item -ItemType Directory -Force -Path $To | Out-Null
  foreach ($f in Get-ChildItem -LiteralPath $From -File -Force) {
    $skip = $false
    foreach ($p in $excludeFiles) { if ($f.Name -like $p) { $skip = $true; break } }
    if (-not $skip) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $To $f.Name) }
  }
  foreach ($d in Get-ChildItem -LiteralPath $From -Directory -Force) {
    if ($excludeDirs -contains $d.Name) { continue }
    Copy-SourceTree $d.FullName (Join-Path $To $d.Name)
  }
}

# Top-level files, then the folders worth shipping. The prompt pack outside the project is not copied.
foreach ($f in Get-ChildItem -LiteralPath $projectRoot -File -Force) {
  $skip = $false
  foreach ($p in $excludeFiles) { if ($f.Name -like $p) { $skip = $true; break } }
  if (-not $skip) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $top $f.Name) }
}
foreach ($dir in @('src', 'tests', 'docs', 'tools')) {
  $src = Join-Path $projectRoot $dir
  if (Test-Path -LiteralPath $src) { Copy-SourceTree $src (Join-Path $top $dir) }
}

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Compress-Archive -Path $top -DestinationPath $zipPath -CompressionLevel Optimal

# Verify the archive: no excluded folders or binary/runtime files inside.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
  $bad = @()
  foreach ($e in $zip.Entries) {
    $full = $e.FullName -replace '\\', '/'
    if ($full -match '(^|/)(bin|obj|publish|artifacts|\.vs|dist|TestResults)(/|$)') { $bad += $full; continue }
    if ($full -match '\.(exe|dll|pdb|msi|msix|appx|nupkg|log|sqlite|db|pdf|zip)$') { $bad += $full }
  }
  $count = $zip.Entries.Count
} finally {
  $zip.Dispose()
}
Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue

if ($bad.Count -gt 0) {
  Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
  Write-Error ("Source ZIP check failed; excluded entries found: " + ($bad -join ', '))
  exit 1
}
Write-Host "Source-only ZIP created: $zipPath ($count entries, exclusions verified)"
