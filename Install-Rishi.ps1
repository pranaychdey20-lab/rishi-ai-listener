param([switch]$SkipVoice, [switch]$NoLaunch)

$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot 'tools\bin'
$scratch = Join-Path $PSScriptRoot ('.work\install-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $bin,$scratch | Out-Null
$env:TEMP = $scratch
$env:TMP = $scratch
$app = Join-Path $PSScriptRoot 'Windows\Rishi.exe'

function Download($url, $file, $algorithm, $expected) {
    & curl.exe --fail --location --retry 2 --silent --show-error --output $file $url
    if ($LASTEXITCODE -ne 0) { throw 'A provider download did not complete.' }
    $digest = (Get-FileHash -LiteralPath $file -Algorithm $algorithm).Hash
    if ($digest -ne $expected) { throw 'A provider download failed checksum verification.' }
}

try {
    if (!(Test-Path -LiteralPath (Join-Path $bin 'codex.exe'))) {
        Write-Host 'Installing Codex CLI in tools\bin'
        $archive = Join-Path $scratch 'codex.tgz'
        Download 'https://github.com/openai/codex/releases/download/rust-v0.169.0/codex-package-x86_64-pc-windows-msvc.tar.gz?download=1' $archive SHA256 '456db280d16f4393cd99a398f11b4a14a3ede68b6bd31610ce41fb10d6b65737'
        $target = New-Item -ItemType Directory (Join-Path $scratch 'codex')
        & tar.exe -xf $archive -C $target
        if ($LASTEXITCODE -ne 0) { throw 'Could not unpack Codex.' }
        $main = Get-ChildItem $target -Recurse -File | Where-Object Name -in 'codex.exe','codex-x86_64-pc-windows-msvc.exe' | Select-Object -First 1
        if (!$main) { throw 'Codex executable is missing from the package.' }
        Get-ChildItem $main.Directory -Filter '*.exe' -File | Copy-Item -Destination $bin
        Copy-Item -LiteralPath $main.FullName -Destination (Join-Path $bin 'codex.exe') -Force
    }
    if (!(Test-Path -LiteralPath (Join-Path $bin 'claude.exe'))) {
        Write-Host 'Installing Claude Code in tools\bin'
        $archive = Join-Path $scratch 'claude.tgz'
        Download 'https://registry.npmjs.org/@anthropic-ai/claude-code-win32-x64/-/claude-code-win32-x64-2.1.332.tgz' $archive SHA1 '756a8edb03226e3524f836f9ca7c8655d78f2ef6'
        $target = New-Item -ItemType Directory (Join-Path $scratch 'claude')
        & tar.exe -xf $archive -C $target
        if ($LASTEXITCODE -ne 0) { throw 'Could not unpack Claude Code.' }
        $main = Get-ChildItem $target -Recurse -File -Filter 'claude.exe' | Select-Object -First 1
        if (!$main) { throw 'Claude executable is missing from the package.' }
        Copy-Item -LiteralPath $main.FullName -Destination (Join-Path $bin 'claude.exe')
    }
    foreach ($name in 'codex', 'claude') {
        & (Join-Path $bin "$name.exe") --version
        if ($LASTEXITCODE) { throw "$name did not start." }
    }
    if (!$SkipVoice) {
        $nvidia = Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue
        & (Join-Path $PSScriptRoot 'Setup-Voice.ps1') -Cuda:([bool]$nvidia)
    }
    if (!$NoLaunch) {
        if (!(Test-Path -LiteralPath $app)) { throw 'Use the Windows installer ZIP, or run Build.ps1 first.' }
        Start-Process -FilePath $app
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ($resolved -eq $scratch -and (Split-Path -Parent $resolved) -eq (Join-Path $PSScriptRoot '.work') -and
        !((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
