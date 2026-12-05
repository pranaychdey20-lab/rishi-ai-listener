@echo off
title Rishi Setup
setlocal
set "RISHI_SETUP_SELF=%~f0"
if not "%~1"=="" set "RISHI_INSTALL_FOLDER=%~1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$s=[IO.File]::ReadAllText($env:RISHI_SETUP_SELF); iex $s.Substring($s.IndexOf('#'+'PSSTART')+9)"
if errorlevel 1 pause
exit /b
#PSSTART
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$repo = 'pranaychdey20-lab/rishi-ai-listener'
$dest = $env:RISHI_INSTALL_FOLDER
if (!$dest) {
    $desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Rishi.lnk'
    if (Test-Path -LiteralPath $desktopLink) {
        $shortcutPath = (New-Object -ComObject WScript.Shell).CreateShortcut($desktopLink).TargetPath
        if ($shortcutPath -and (Test-Path -LiteralPath $shortcutPath) -and
            (Split-Path -Leaf $shortcutPath) -eq 'Rishi.exe' -and
            (Split-Path -Leaf (Split-Path -Parent $shortcutPath)) -eq 'Windows') {
            $dest = Split-Path -Parent (Split-Path -Parent $shortcutPath)
        }
    }
}
if (!$dest) { $dest = Join-Path $env:LOCALAPPDATA 'Rishi' }
$dest = [IO.Path]::GetFullPath($dest)
$zip = $null
try {
    if ($env:RISHI_WAIT_PID -match '^[1-9][0-9]*$') {
        Wait-Process -Id ([int]$env:RISHI_WAIT_PID) -Timeout 30 -ErrorAction SilentlyContinue
    }
    $running = @(Get-Process Rishi,'Rishi Updated','Rishi API Update' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [IO.Path]::GetDirectoryName($_.Path) -eq (Join-Path $dest 'Windows')
    })
    if ($running.Count) { throw 'Quit Rishi from the tray and open this installer again.' }
    Write-Host 'Finding the Rishi build...'
    $route = 'latest'
    if ($env:RISHI_RELEASE_TAG) {
        if ($env:RISHI_RELEASE_TAG -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid release version.' }
        $route = 'tags/' + $env:RISHI_RELEASE_TAG
    }
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/$route" -Headers @{ 'User-Agent' = 'rishi-setup' }
    $asset = $release.assets | Where-Object name -eq 'Rishi-Windows.zip' | Select-Object -First 1
    if (!$asset -or $asset.digest -notmatch '^sha256:[0-9a-f]{64}$' -or
        $asset.browser_download_url -ne "https://github.com/$repo/releases/download/$($release.tag_name)/Rishi-Windows.zip") {
        throw 'The release has no verified Windows build.'
    }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $work = Join-Path $dest '.work'
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $zip = Join-Path $work ('rishi-' + [Guid]::NewGuid().ToString('N') + '.zip')
    Write-Host "Downloading Rishi $($release.tag_name)..."
    Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
    if ((Get-FileHash -LiteralPath $zip).Hash -ne $asset.digest.Substring(7)) { throw 'The download failed checksum verification.' }
    Expand-Archive -LiteralPath $zip -DestinationPath $dest -Force
    Remove-Item -LiteralPath $zip -Force
    $shell = New-Object -ComObject WScript.Shell
    foreach ($folder in [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop')) {
        $link = $shell.CreateShortcut((Join-Path $folder 'Rishi.lnk'))
        $link.TargetPath = Join-Path $dest 'Windows\Rishi.exe'
        $link.WorkingDirectory = Join-Path $dest 'Windows'
        $link.IconLocation = $link.TargetPath + ',0'
        $link.Save()
    }
    Write-Host 'Installing CLIs, Whisper and Sherpa (first run downloads about 2 GB)...'
    & (Join-Path $dest 'Install-Rishi.ps1')
    Write-Host 'Rishi is installed. Sign in or add an API key under Settings.'
} catch {
    Write-Host ('Setup failed: ' + $_.Exception.Message) -ForegroundColor Red
    if ($env:RISHI_WAIT_PID) { Read-Host 'Press Enter to close setup' }
    exit 1
} finally {
    if ($zip -and (Test-Path -LiteralPath $zip)) { Remove-Item -LiteralPath $zip -Force }
}
