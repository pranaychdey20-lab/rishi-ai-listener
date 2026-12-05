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
$stage = $null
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
    $work = Join-Path $dest '.work'
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    function Receive-Asset($name, $path) {
        $file = $release.assets | Where-Object name -eq $name | Select-Object -First 1
        if (!$file -or $file.digest -notmatch '^sha256:[0-9a-f]{64}$' -or
            $file.browser_download_url -ne "https://github.com/$repo/releases/download/$($release.tag_name)/$name") {
            throw "The release has no verified $name."
        }
        Invoke-WebRequest $file.browser_download_url -OutFile $path -UseBasicParsing
        if ((Get-FileHash -LiteralPath $path).Hash -ne $file.digest.Substring(7)) { throw 'The download failed checksum verification.' }
    }

    $versionPath = Join-Path $dest 'Windows\version.txt'
    if ($env:RISHI_WAIT_PID -and (Test-Path -LiteralPath $versionPath -PathType Leaf)) {
        $base = [IO.File]::ReadAllText($versionPath).Trim()
        $patch = "Rishi-Patch-Windows-$base.zip"
        if ($base -match '^v[0-9]+\.[0-9]+\.[0-9]+$' -and ($release.assets.name -contains $patch)) {
            $stage = Join-Path $work ('patch-' + [Guid]::NewGuid().ToString('N'))
            $zip = Join-Path $work ('release-' + [Guid]::NewGuid().ToString('N') + '.zip')
            try {
                Write-Host "Downloading the small update to $($release.tag_name)..."
                Receive-Asset $patch $zip
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $archive = [IO.Compression.ZipFile]::OpenRead($zip)
                try {
                    $names = @{}
                    foreach ($entry in $archive.Entries) {
                        if ($entry.FullName -cnotmatch '^Windows/[a-zA-Z0-9_ .@+(),/-]+$' -or
                            $entry.FullName -match '(^|/)\.{1,2}(/|$)|[.](/|$)' -or $names.ContainsKey($entry.FullName)) {
                            throw 'The patch contains an invalid path.'
                        }
                        $names[$entry.FullName] = $true
                    }
                    if (!$names.ContainsKey('Windows/version.txt')) { throw 'The update version is missing.' }
                } finally { $archive.Dispose() }
                New-Item -ItemType Directory -Path $stage | Out-Null
                $appDir = Join-Path $dest 'Windows'
                if ((Get-Item -LiteralPath $appDir).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The Windows app folder is redirected.' }
                Copy-Item -LiteralPath $appDir -Destination $stage -Recurse
                Expand-Archive -LiteralPath $zip -DestinationPath $stage -Force
                $next = Join-Path $stage 'Windows'
                if ([IO.File]::ReadAllText((Join-Path $next 'version.txt')).Trim() -ne $release.tag_name) { throw 'Wrong patch version.' }
                $backup = Join-Path $stage 'previous'
                Move-Item -LiteralPath $appDir -Destination $backup
                try {
                    Move-Item -LiteralPath $next -Destination $appDir
                    Start-Process -FilePath (Join-Path $appDir 'Rishi.exe')
                    return
                } catch {
                    if (!(Test-Path -LiteralPath $appDir)) { Move-Item -LiteralPath $backup -Destination $appDir }
                    throw
                }
            } catch {
                Write-Host 'The patch could not be applied. Using the full update.'
            }
        }
    }
    if (!$zip) { $zip = Join-Path $work ('release-' + [Guid]::NewGuid().ToString('N') + '.zip') }
    Write-Host "Downloading Rishi $($release.tag_name)..."
    Receive-Asset 'Rishi-Windows.zip' $zip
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
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        $workPath = (Resolve-Path -LiteralPath $work).Path
        if ((Split-Path -Parent $resolved) -eq $workPath -and (Split-Path -Leaf $resolved) -match '^patch-[a-f0-9]{32}$' -and
            !((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
