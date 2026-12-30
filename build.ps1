<#
.SYNOPSIS
    Builds, tests, and packages standalone Windows x64 releases of DropPad (single-file DropPad.exe + portable ZIP).
#>
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$PublishDir = Join-Path $RepoRoot "publish\$Runtime"
$DistDir = Join-Path $RepoRoot "publish\dist"
$SingleExePath = Join-Path $DistDir "DropPad.exe"
$ZipPath = Join-Path $DistDir "DropPad-$Runtime.zip"
$ChecksumsPath = Join-Path $DistDir "SHA256SUMS.txt"

Write-Host "==> Cleaning previous publish artifacts..." -ForegroundColor Cyan
if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

if (-not $SkipTests) {
    Write-Host "==> Running Core & Media unit test suites..." -ForegroundColor Cyan
    dotnet test "$RepoRoot\tests\DropPad.Core.Tests\DropPad.Core.Tests.csproj" -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Core tests failed." }
    dotnet test "$RepoRoot\tests\DropPad.Media.Tests\DropPad.Media.Tests.csproj" -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Media tests failed." }
}

Write-Host "==> Publishing self-contained single-file DropPad ($Runtime, $Configuration)..." -ForegroundColor Cyan
dotnet publish "$RepoRoot\src\DropPad.App\DropPad.App.csproj" `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Safety invariant: never bundle ONNX weights inside the application package.
$BundledModels = Get-ChildItem -Path $PublishDir -Filter "*.onnx" -Recurse
if ($BundledModels.Count -gt 0) {
    throw "Build rejected: ONNX model weights must not be bundled in the release package."
}

Copy-Item (Join-Path $PublishDir "DropPad.exe") $SingleExePath -Force

Write-Host "==> Creating portable archive $ZipPath..." -ForegroundColor Cyan
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path "$PublishDir\*" -DestinationPath $ZipPath -CompressionLevel Optimal

Write-Host "==> Generating SHA256SUMS.txt..." -ForegroundColor Cyan
$ExeHash = (Get-FileHash -Path $SingleExePath -Algorithm SHA256).Hash.ToLowerInvariant()
$ZipHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
@(
    "$ExeHash  DropPad.exe"
    "$ZipHash  $(Split-Path -Leaf $ZipPath)"
) | Set-Content -Path $ChecksumsPath -Encoding UTF8

# Optional: compile Inno Setup installer if ISCC is available.
$Iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if ($Iscc) {
    Write-Host "==> Compiling Windows installer via Inno Setup..." -ForegroundColor Cyan
    & $Iscc.Source "/DSourceDir=$PublishDir" "/DOutputDir=$DistDir" "$RepoRoot\installer\DropPad.iss"
    if ($LASTEXITCODE -eq 0) {
        $SetupExe = Get-ChildItem -Path $DistDir -Filter "DropPad-Setup-*.exe" | Select-Object -First 1
        if ($SetupExe) {
            $SetupHash = (Get-FileHash -Path $SetupExe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$SetupHash  $($SetupExe.Name)" | Add-Content -Path $ChecksumsPath -Encoding UTF8
        }
    }
} else {
    Write-Host "    (Inno Setup ISCC.exe not found; skipped Setup installer - standalone DropPad.exe and portable ZIP are ready.)" -ForegroundColor DarkGray
}

Write-Host "==> Done! Artifacts in $DistDir" -ForegroundColor Green
Get-Content $ChecksumsPath
