<#
.SYNOPSIS
    Installs DropPad per-user to %LOCALAPPDATA%\Programs\DropPad with Start Menu & Desktop shortcuts,
    Add/Remove Programs entry, and launches DropPad cleanly via Windows Explorer.
#>
$ErrorActionPreference = "Stop"

$SourceDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) "publish\DropPad"
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\DropPad"
$ExePath = Join-Path $InstallDir "DropPad.exe"
$IconPath = Join-Path $InstallDir "Assets\DropPad.ico"

if (-not (Test-Path (Join-Path $SourceDir "DropPad.exe"))) {
    throw "Published DropPad.exe not found at $SourceDir"
}

# Stop any running DropPad / DropShelf instance so files aren't locked
Get-Process -Name "DropPad", "DropShelf" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 350

# Copy fresh release build to %LOCALAPPDATA%\Programs\DropPad
if (Test-Path $InstallDir) {
    Remove-Item $InstallDir -Recurse -Force
}
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path "$SourceDir\*" -Destination $InstallDir -Recurse -Force

# Create Start Menu & Desktop shortcuts with the crisp DropPad.ico logo
$WshShell = New-Object -ComObject WScript.Shell
$StartMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\DropPad.lnk"
$DesktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "DropPad.lnk"

foreach ($lnkPath in @($StartMenuShortcut, $DesktopShortcut)) {
    $sc = $WshShell.CreateShortcut($lnkPath)
    $sc.TargetPath = $ExePath
    $sc.WorkingDirectory = $InstallDir
    $sc.IconLocation = "$IconPath,0"
    $sc.Description = "DropPad — Floating File Shelf & Quick-Action Dock"
    $sc.Save()
}

# Register per-user Windows Installed Apps (Settings -> Apps -> Installed apps) entry with Uninstall command
$UninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DropPad"
New-Item -Path $UninstallKey -Force | Out-Null
$SizeKB = [int]((Get-ChildItem $InstallDir -Recurse | Measure-Object -Property Length -Sum).Sum / 1024)
Set-ItemProperty -Path $UninstallKey -Name "DisplayName" -Value "DropPad"
Set-ItemProperty -Path $UninstallKey -Name "DisplayVersion" -Value "1.0.0"
Set-ItemProperty -Path $UninstallKey -Name "Publisher" -Value "DropPad"
Set-ItemProperty -Path $UninstallKey -Name "DisplayIcon" -Value $IconPath
Set-ItemProperty -Path $UninstallKey -Name "InstallLocation" -Value $InstallDir
Set-ItemProperty -Path $UninstallKey -Name "EstimatedSize" -Value $SizeKB -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoModify" -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoRepair" -Value 1 -Type DWord
$UninstallCmd = "powershell.exe -NoProfile -WindowStyle Hidden -Command `"Get-Process DropPad -ErrorAction SilentlyContinue | Stop-Process -Force; Remove-Item '$InstallDir' -Recurse -Force -ErrorAction SilentlyContinue; Remove-Item '$StartMenuShortcut','$DesktopShortcut' -Force -ErrorAction SilentlyContinue; Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DropPad' -Recurse -Force -ErrorAction SilentlyContinue`""
Set-ItemProperty -Path $UninstallKey -Name "UninstallString" -Value $UninstallCmd

# Launch DropPad detached via Explorer so it stays running independently on the laptop
Start-Process "explorer.exe" -ArgumentList "`"$ExePath`""

Write-Host "Installed DropPad to: $InstallDir"
Write-Host "Start Menu shortcut:  $StartMenuShortcut"
Write-Host "Desktop shortcut:     $DesktopShortcut"
Write-Host "Launched DropPad.exe!"
