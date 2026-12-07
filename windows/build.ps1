param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projPath = Join-Path $scriptDir "DisplayTinker.csproj"
$publishDir = Join-Path $scriptDir "publish"
$zipPath = Join-Path $scriptDir "DisplayTinker-Windows-v$Version.zip"

if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}
if (Test-Path $zipPath) {
    Remove-Item -Force $zipPath
}

Write-Host "Publishing DisplayTinker for Windows (win-x64, single-file)..."
dotnet publish $projPath `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exePath = Join-Path $publishDir "DisplayTinker.exe"
if (-not (Test-Path $exePath)) {
    throw "Expected output executable not found at $exePath"
}

Compress-Archive -Path $exePath -DestinationPath $zipPath -CompressionLevel Optimal

$exeSize = (Get-Item $exePath).Length
$zipSize = (Get-Item $zipPath).Length
Write-Host "Built: $exePath ($exeSize bytes)"
Write-Host "Packaged: $zipPath ($zipSize bytes)"
