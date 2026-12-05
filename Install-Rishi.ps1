param([switch]$SkipVoice, [switch]$NoLaunch)

$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot 'tools\bin'
$scratch = Join-Path $PSScriptRoot ('.work\install-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $bin,$scratch | Out-Null
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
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
    if (!(Test-Path -LiteralPath $app)) { throw 'Extract the Windows installer ZIP before opening Install Rishi.' }
    & (Join-Path $PSScriptRoot 'Setup-Pdf.ps1')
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
        $toolRoot = Join-Path $PSScriptRoot 'tools'
        $nemotron = Join-Path $toolRoot 'sherpa\nemotron'
        $model = Join-Path $nemotron 'sherpa-onnx-nemotron-speech-streaming-en-0.6b-560ms-int8-2026-04-25'
        $runtime = Join-Path $nemotron 'sherpa-onnx-v2.0.3-win-x64-shared-MT-Release-no-tts'
        $runtimeDll = Get-ChildItem -LiteralPath $runtime -Filter 'sherpa-onnx-c-api.dll' -File -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        $missing = @('encoder.int8.onnx','decoder.int8.onnx','joiner.int8.onnx','tokens.txt' | Where-Object {
            $path = Join-Path $model $_
            !(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0
        })
        if (!$runtimeDll -or $missing.Count) {
            & (Join-Path $PSScriptRoot 'Setup-Voice.ps1') -Engine Sherpa
        }
        $whisper = Join-Path $toolRoot 'whisper'
        $turbo = Join-Path $whisper 'ggml-large-v3-turbo-q5_0.bin'
        $whisperReady = (Test-Path -LiteralPath $turbo -PathType Leaf) -and (Get-Item -LiteralPath $turbo).Length -gt 0 -and
            (Test-Path -LiteralPath (Join-Path $whisper 'Release\whisper-cli.exe') -PathType Leaf)
        $cudaReady = Test-Path -LiteralPath (Join-Path $whisper 'cuda\Release\whisper-cli.exe') -PathType Leaf
        if (!$whisperReady -or ($nvidia -and !$cudaReady)) {
            & (Join-Path $PSScriptRoot 'Setup-Voice.ps1') -Engine Whisper -Cuda:([bool]$nvidia)
        }
        Write-Host 'Whisper and Nemotron are ready.'
    }
    if (!$NoLaunch) {
        Start-Process -FilePath $app
    }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ($resolved -eq $scratch -and (Split-Path -Parent $resolved) -eq (Join-Path $PSScriptRoot '.work') -and
        !((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
