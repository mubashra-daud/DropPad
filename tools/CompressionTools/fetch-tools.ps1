<#
.SYNOPSIS
    Downloads official Windows x64 lossless compression helpers (oxipng.exe, qpdf.exe, jpegtran.exe)
    into tools\CompressionTools\bin\ and generates a SHA-256 manifest.json verified by DropShelf at runtime.
#>
$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$BinDir = Join-Path $ScriptDir "bin"
$TempDir = Join-Path $env:TEMP "dropshelf-fetch-tools-$([guid]::NewGuid().ToString('N'))"

New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
New-Item -ItemType Directory -Path $TempDir -Force | Out-Null

$Headers = @{ "User-Agent" = "DropShelf-Windows-Builder" }
$Hashes = @{}

function Add-ToolHash([string]$FileName) {
    $full = Join-Path $BinDir $FileName
    if (Test-Path $full) {
        $Hashes[$FileName] = (Get-FileHash -Path $full -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

try {
    # 1. oxipng (official GitHub release, MIT)
    Write-Host "==> Fetching latest oxipng (Windows x64)..." -ForegroundColor Cyan
    $oxiRel = Invoke-RestMethod -Uri "https://api.github.com/repos/shssoichiro/oxipng/releases/latest" -Headers $Headers
    $oxiAsset = $oxiRel.assets | Where-Object { $_.name -match 'x86_64-pc-windows-msvc\.zip$' } | Select-Object -First 1
    if ($oxiAsset) {
        $zip = Join-Path $TempDir $oxiAsset.name
        Invoke-WebRequest -Uri $oxiAsset.browser_download_url -OutFile $zip -Headers $Headers
        $extract = Join-Path $TempDir "oxipng"
        Expand-Archive -Path $zip -DestinationPath $extract -Force
        $exe = Get-ChildItem -Path $extract -Filter "oxipng.exe" -Recurse | Select-Object -First 1
        if ($exe) {
            Copy-Item $exe.FullName (Join-Path $BinDir "oxipng.exe") -Force
            Add-ToolHash "oxipng.exe"
            Write-Host "    Installed oxipng.exe ($($oxiRel.tag_name))" -ForegroundColor Green
        }
    }

    # 2. qpdf (official GitHub release, Apache 2.0)
    Write-Host "==> Fetching latest qpdf (Windows x64 MSVC)..." -ForegroundColor Cyan
    $qpdfRel = Invoke-RestMethod -Uri "https://api.github.com/repos/qpdf/qpdf/releases/latest" -Headers $Headers
    $qpdfAsset = $qpdfRel.assets | Where-Object { $_.name -match 'msvc64\.zip$' } | Select-Object -First 1
    if ($qpdfAsset) {
        $zip = Join-Path $TempDir $qpdfAsset.name
        Invoke-WebRequest -Uri $qpdfAsset.browser_download_url -OutFile $zip -Headers $Headers
        $extract = Join-Path $TempDir "qpdf"
        Expand-Archive -Path $zip -DestinationPath $extract -Force
        $qpdfExe = Get-ChildItem -Path $extract -Filter "qpdf.exe" -Recurse | Select-Object -First 1
        if ($qpdfExe) {
            $qpdfBinDir = $qpdfExe.DirectoryName
            Copy-Item (Join-Path $qpdfBinDir "qpdf.exe") $BinDir -Force
            Get-ChildItem -Path $qpdfBinDir -Filter "*.dll" | ForEach-Object { Copy-Item $_.FullName $BinDir -Force }
            Add-ToolHash "qpdf.exe"
            Write-Host "    Installed qpdf.exe + companion DLLs ($($qpdfRel.tag_name))" -ForegroundColor Green
        }
    }

    # 3. jpegtran (mozjpeg / libjpeg-turbo official Windows x64 binaries)
    Write-Host "==> Fetching jpegtran (Windows x64)..." -ForegroundColor Cyan
    $ljtRel = Invoke-RestMethod -Uri "https://api.github.com/repos/libjpeg-turbo/libjpeg-turbo/releases/latest" -Headers $Headers
    # Note: official libjpeg-turbo Windows releases ship as .exe installers or mozjpeg ships zip; check for zip first
    $ljtZip = $ljtRel.assets | Where-Object { $_.name -match 'vc64.*\.zip$' } | Select-Object -First 1
    if ($ljtZip) {
        $zip = Join-Path $TempDir $ljtZip.name
        Invoke-WebRequest -Uri $ljtZip.browser_download_url -OutFile $zip -Headers $Headers
        $extract = Join-Path $TempDir "ljt"
        Expand-Archive -Path $zip -DestinationPath $extract -Force
        $jt = Get-ChildItem -Path $extract -Filter "jpegtran.exe" -Recurse | Select-Object -First 1
        if ($jt) {
            Copy-Item $jt.FullName (Join-Path $BinDir "jpegtran.exe") -Force
            Get-ChildItem -Path $jt.DirectoryName -Filter "*.dll" | ForEach-Object { Copy-Item $_.FullName $BinDir -Force }
            Add-ToolHash "jpegtran.exe"
            Write-Host "    Installed jpegtran.exe ($($ljtRel.tag_name))" -ForegroundColor Green
        }
    } else {
        # Fallback: official ImageMagick/mozjpeg portable jpegtran release if libjpeg-turbo only shipped .exe installer
        Write-Host "    libjpeg-turbo ships .exe installer; checking mozjpeg portable zip..." -ForegroundColor DarkGray
        $mozRel = Invoke-RestMethod -Uri "https://api.github.com/repos/mozilla/mozjpeg/releases/latest" -Headers $Headers -ErrorAction SilentlyContinue
        $mozZip = $mozRel.assets | Where-Object { $_.name -match 'win64.*\.zip$' -or $_.name -match 'x64.*\.zip$' } | Select-Object -First 1
        if ($mozZip) {
            $zip = Join-Path $TempDir $mozZip.name
            Invoke-WebRequest -Uri $mozZip.browser_download_url -OutFile $zip -Headers $Headers
            $extract = Join-Path $TempDir "moz"
            Expand-Archive -Path $zip -DestinationPath $extract -Force
            $jt = Get-ChildItem -Path $extract -Filter "jpegtran*.exe" -Recurse | Select-Object -First 1
            if ($jt) {
                Copy-Item $jt.FullName (Join-Path $BinDir "jpegtran.exe") -Force
                Get-ChildItem -Path $jt.DirectoryName -Filter "*.dll" | ForEach-Object { Copy-Item $_.FullName $BinDir -Force }
                Add-ToolHash "jpegtran.exe"
                Write-Host "    Installed jpegtran.exe (mozjpeg)" -ForegroundColor Green
            }
        }
    }

    $manifestObj = @{ Sha256ByFileName = $Hashes }
    $manifestPath = Join-Path $BinDir "manifest.json"
    $manifestObj | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding UTF8
    Write-Host "==> Wrote SHA-256 manifest to $manifestPath" -ForegroundColor Green
    Get-Content $manifestPath
}
finally {
    if (Test-Path $TempDir) { Remove-Item $TempDir -Recurse -Force -ErrorAction SilentlyContinue }
}
