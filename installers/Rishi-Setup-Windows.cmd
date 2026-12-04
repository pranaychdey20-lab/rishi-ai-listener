@echo off
title Rishi Setup
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$s=[IO.File]::ReadAllText('%~f0'); iex $s.Substring($s.IndexOf('#'+'PSSTART')+9)"
if errorlevel 1 pause
exit /b
#PSSTART
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$repo = 'pranaychdey20-lab/rishi-ai-listener'
$dest = Join-Path $env:LOCALAPPDATA 'Rishi'
try {
    Write-Host 'Finding the latest Rishi build...'
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'rishi-setup' }
    $asset = $release.assets | Where-Object name -eq 'Rishi-Windows.zip' | Select-Object -First 1
    if (!$asset) { throw 'The latest release has no Windows build.' }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $zip = Join-Path $env:TEMP ('rishi-' + [Guid]::NewGuid().ToString('N') + '.zip')
    Write-Host "Downloading Rishi $($release.tag_name)..."
    Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
    Get-Process Rishi -ErrorAction SilentlyContinue | Stop-Process -Force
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
    exit 1
}
