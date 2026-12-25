<#
.SYNOPSIS
  Builds the portable, single-file Scanify.exe in the project root.

.DESCRIPTION
  Publishes the app self-contained for win-x64 as one file (PublishSingleFile) with the
  .NET runtime, OpenCV native libraries, SQLite, PDFsharp, WebView2 loader, the app icon
  and wwwroot UI bundled. Native libraries and content are extracted to a temporary
  folder by .NET on first launch, so the output is a single portable Scanify.exe.

  No installer is produced. Runtime data still lives in %LOCALAPPDATA%\Scanify
  (override with SCANIFY_DATA_DIR); the Microsoft Edge WebView2 Runtime must be
  installed on the PC (standard on Windows 11 and current Windows 10).

.PARAMETER StageOnly
  Leave the output in artifacts\standalone\win-x64 and do not copy it to .\Scanify.exe.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build-standalone.ps1
#>
param(
  [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $projectRoot 'src\IdCardScanner.App\IdCardScanner.App.csproj'
$stage = Join-Path $projectRoot 'artifacts\standalone\win-x64'
$outputExe = Join-Path $projectRoot 'Scanify.exe'

if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

& dotnet publish $appProject `
  -c Release -r win-x64 --self-contained true -o $stage --nologo -v m `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:IncludeAllContentForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$stagedExe = Join-Path $stage 'Scanify.exe'
if (-not (Test-Path -LiteralPath $stagedExe)) { throw "Standalone exe was not produced at $stagedExe" }

$extras = @(Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -ne 'Scanify.exe' })
if ($extras.Count -gt 0) {
  Write-Host "Other files left in the publish folder (not part of the single-file exe): $((($extras | ForEach-Object Name) -join ', '))"
}

if (-not $StageOnly) {
  Copy-Item -LiteralPath $stagedExe -Destination $outputExe -Force
  $size = [Math]::Round((Get-Item -LiteralPath $outputExe).Length / 1MB, 2)
  $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $outputExe).Hash
  Write-Host "Standalone exe created: $outputExe ($size MB)"
  Write-Host "SHA256: $hash"
} else {
  Write-Host "Staged standalone exe: $stagedExe"
}
