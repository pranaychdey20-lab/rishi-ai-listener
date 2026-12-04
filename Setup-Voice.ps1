param(
    [ValidateSet('Both', 'Sherpa', 'Whisper', 'Parakeet')][string]$Engine = 'Both',
    [ValidateSet('Tiny', 'Small', 'Turbo')][string]$WhisperModel = 'Turbo',
    [ValidateSet('Zipformer', 'Nemotron')][string]$SherpaModel = 'Nemotron',
    [switch]$Cuda,
    [switch]$Fast
)

$ErrorActionPreference = 'Stop'
$scratch = Join-Path $PSScriptRoot '.work\voice'
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$env:TEMP = $scratch
$env:TMP = $scratch

function Get-VerifiedFile($Url, $Destination, $Algorithm, $Hash, $MaxTime = 300) {
    if ((Test-Path -LiteralPath $Destination) -and ((Get-FileHash -LiteralPath $Destination -Algorithm $Algorithm).Hash -eq $Hash)) { return }
    $partial = "$Destination.part"
    Write-Host "Downloading $([IO.Path]::GetFileName($Destination))"
    try {
        & curl.exe --fail --location --connect-timeout 12 --max-time $MaxTime --retry 2 --silent --show-error --output $partial $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed for $Url" }
        if ((Get-FileHash -LiteralPath $partial -Algorithm $Algorithm).Hash -ne $Hash) { throw 'Downloaded file hash did not match the upstream release.' }
        Move-Item -LiteralPath $partial -Destination $Destination -Force
    } finally {
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
    }
}

if ($Engine -in 'Both','Sherpa' -and $SherpaModel -eq 'Nemotron') {
    $target = Join-Path $PSScriptRoot 'tools\sherpa\nemotron'
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $runtime = 'sherpa-onnx-v2.0.3-win-x64-shared-MT-Release-no-tts.tar.bz2'
    $model = 'sherpa-onnx-nemotron-speech-streaming-en-0.6b-560ms-int8-2026-04-25.tar.bz2'
    Get-VerifiedFile "https://github.com/k2-fsa/sherpa-onnx/releases/download/v2.0.3/${runtime}?download=1" (Join-Path $target $runtime) SHA256 'e1536db1fcd1dde829f3cf26dfdbf60909aee6984983f6cd16b03b1352ac43fc'
    Get-VerifiedFile "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/${model}?download=1" (Join-Path $target $model) SHA256 '78e2b79fcf7271553a74402a76b771b09ea40117a39566a79f52235b23db6358'
    foreach ($archive in $runtime,$model) {
        & tar.exe -xf (Join-Path $target $archive) -C $target
        if ($LASTEXITCODE -ne 0) { throw "Could not extract $archive." }
    }
    Write-Host "Local Sherpa Nemotron is ready in $target."
} elseif ($Engine -in 'Both','Sherpa') {
    $target = Join-Path $PSScriptRoot 'tools\sherpa'
    $runtime = Join-Path $target 'runtime'
    $model = Join-Path $target 'model'
    New-Item -ItemType Directory -Force -Path $runtime,$model | Out-Null
    $archive = 'sherpa-onnx-v1.12.28-win-x64-shared-MT-Release-no-tts.tar.bz2'
    $package = Join-Path $target $archive
    Get-VerifiedFile "https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.12.28/$archive" $package SHA256 '51bb342ff7a54afb201700c1c0c3d2a8e82c3895e60d79f13069ad86082df687'
    & tar.exe -xf $package -C $runtime --include '*.dll'
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the Sherpa-ONNX runtime.' }
    $repo = 'https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26/resolve/6037ea0'
    Get-VerifiedFile "$repo/encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx" (Join-Path $model 'encoder.onnx') SHA256 '563fde436d16cf7607cf408cd6b30909819d03162652ef389c2450ced3f45ac1'
    Get-VerifiedFile "$repo/decoder-epoch-99-avg-1-chunk-16-left-128.onnx" (Join-Path $model 'decoder.onnx') SHA256 '7bf787f90b194b307e5a4ad6a34fadb4e748304c35f78a8d66358a05b13ee6ef'
    Get-VerifiedFile "$repo/joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx" (Join-Path $model 'joiner.onnx') SHA256 'd944208d660d67c8d72cd2acaeac971fa5ceb8c80e76c1968148846fedd6e297'
    Get-VerifiedFile "$repo/tokens.txt" (Join-Path $model 'tokens.txt') SHA256 '49e3c2646595fd907228b3c6787069658f67b17377c60aeb8619c4551b2316fb'
    Write-Host "Local Sherpa-ONNX is ready in $target."
}

if ($Engine -eq 'Parakeet') {
    # NVIDIA Parakeet TDT 0.6B v2 (English) on any Windows graphics card through ONNX Runtime DirectML. uv sets up its own Python here.
    $target = Join-Path $PSScriptRoot 'tools\parakeet'
    $model = Join-Path $target 'model'
    New-Item -ItemType Directory -Force -Path $model | Out-Null
    $uvZip = Join-Path $target 'uv.zip'
    Get-VerifiedFile 'https://github.com/astral-sh/uv/releases/download/0.13.12/uv-x86_64-pc-windows-msvc.zip' $uvZip SHA256 '12c4aa5774d2924cbc8b9b7a6b351951f9dfc5d7f11995742ed558434114bd1d'
    Expand-Archive -LiteralPath $uvZip -DestinationPath (Join-Path $target 'uv') -Force
    Remove-Item -LiteralPath $uvZip
    $uv = Join-Path $target 'uv\uv.exe'
    $env:UV_PYTHON_INSTALL_DIR = Join-Path $target 'python'
    $env:UV_CACHE_DIR = Join-Path $target 'uv-cache'
    $python = Join-Path $target 'env\Scripts\python.exe'
    if (!(Test-Path -LiteralPath $python)) {
        Write-Host 'Setting up Python'
        & $uv venv --python 3.12 (Join-Path $target 'env')
        if ($LASTEXITCODE -ne 0) { throw 'Could not set up Python for Parakeet.' }
    }
    Write-Host 'Installing ONNX Runtime'
    & $uv pip install --python $python 'onnxruntime-directml==1.24.4' 'onnx-asr==0.12.0' numpy
    if ($LASTEXITCODE -ne 0) { throw 'Could not install ONNX Runtime for Parakeet.' }
    Remove-Item -LiteralPath $env:UV_CACHE_DIR -Recurse -Force -ErrorAction SilentlyContinue
    $hf = 'https://huggingface.co/istupakov/parakeet-tdt-0.6b-v2-onnx/resolve/main'
    $files = [ordered]@{
        'config.json' = '666903c76b9798caf2c210afd4f6cd60b08a8dbf9800ec8d7a3bc0d2148ac466'
        'vocab.txt' = 'ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d'
        'nemo128.onnx' = 'a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f'
        'decoder_joint-model.onnx' = 'cbb52a07bd70ab5b67f8439d4b3cd8704b18467b4430bcacb5adabe154b8d191'
        'encoder-model.onnx' = '3987bcd28175d829d12888a996a84e8f62a0e374d9ffd640662c1515adc679d3'
        'encoder-model.onnx.data' = '4dab7362d4874d85965045b1e41b2d61dd2cc0fb25671a7f6b3dc47bf120cc41'
    }
    foreach ($name in $files.Keys) { Get-VerifiedFile "$hf/${name}?download=1" (Join-Path $model $name) SHA256 $files[$name] 7200 }
    Set-Content -LiteralPath (Join-Path $target 'worker.py') -Encoding UTF8 -Value @'
"""Parakeet TDT 0.6B v2 worker for the bridge (bridge/parakeet.mjs). Loads the model once on the GPU (DirectML on Windows: any graphics
card; Core ML on a Mac; else the processor), prints READY <provider>, then for every stdin line {"wav": path} prints one JSON line
{"segments": [{start, end, text}]} or {"error": "..."}. Usage: python parakeet_worker.py <model dir>"""
import json, sys, wave
import numpy as np
import onnxruntime as ort
import onnx_asr

ort.set_default_logger_severity(3)  # no per-node placement warnings
available = ort.get_available_providers()
wanted = [p for p in ('DmlExecutionProvider', 'CoreMLExecutionProvider') if p in available]
model = None
for provider in wanted + ['CPUExecutionProvider']:
    try:
        model = onnx_asr.load_model('nemo-parakeet-tdt-0.6b-v2', sys.argv[1], providers=[provider]).with_timestamps()
        break
    except Exception as e:  # a GPU that cannot run it: the next one
        print(f'{provider} failed: {e}', file=sys.stderr)
if model is None:
    print(json.dumps({'error': 'Parakeet could not start on this computer.'}), flush=True)
    sys.exit(1)
print('READY', provider, flush=True)


def segments(result):
    """Word pieces with start times -> lines that end at a sentence end or after ~15 s."""
    out, words, start = [], '', None
    toks, times = list(result.tokens), list(result.timestamps)
    for i, (tok, t) in enumerate(zip(toks, times)):
        if start is None:
            start = t
        words += tok
        nxt = times[i + 1] if i + 1 < len(times) else t + 0.6
        end = tok.strip()
        if (end and end[-1] in '.?!') or nxt - start > 15 or i + 1 == len(toks):
            if words.strip():
                out.append({'start': round(start, 2), 'end': round(nxt, 2), 'text': words.strip()})
            words, start = '', None
    return out


for line in sys.stdin:
    try:
        path = json.loads(line.lstrip('﻿'))['wav']  # a Windows app may send a byte-order mark first
        with wave.open(path) as w:
            audio = np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16).astype(np.float32) / 32768
        print(json.dumps({'segments': segments(model.recognize(audio, sample_rate=16000))}), flush=True)
    except Exception as e:
        print(json.dumps({'error': str(e)}), flush=True)
'@
    Write-Host "Local Parakeet is ready in $target."
}

if ($Engine -in 'Both','Whisper') {
    $target = Join-Path $PSScriptRoot 'tools\whisper'
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $zip = Join-Path $target 'whisper-bin-x64.zip'
    if ($Fast) { $WhisperModel = 'Tiny' }
    $models = @{
        Tiny = @('tiny.en', 'SHA1', 'c78c86eb1a8faa21b369bcd33207cc90d64ae9df')
        Small = @('small.en-q5_1', 'SHA256', 'bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30')
        Turbo = @('large-v3-turbo-q5_0', 'SHA256', '394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2')
    }
    $modelName, $algorithm, $modelHash = $models[$WhisperModel]
    Get-VerifiedFile 'https://github.com/ggml-org/whisper.cpp/releases/download/v1.8.3/whisper-bin-x64.zip' $zip SHA256 'd824b1e37599f882b396e73f1ee0bfd5d0529f700314c48311dcbd00b803321d'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (!(Test-Path -LiteralPath (Join-Path $target 'Release\whisper-cli.exe'))) {
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $target)
    }
    Get-VerifiedFile "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$modelName.bin" (Join-Path $target "ggml-$modelName.bin") $algorithm $modelHash
    if ($Cuda) {
        $cudaFolder = Join-Path $target 'cuda'
        New-Item -ItemType Directory -Force -Path $cudaFolder | Out-Null
        $cudaZip = Join-Path $cudaFolder 'whisper-cublas-12.4.0-bin-x64.zip'
        Get-VerifiedFile 'https://github.com/ggml-org/whisper.cpp/releases/download/v1.8.3/whisper-cublas-12.4.0-bin-x64.zip?download=1' $cudaZip SHA256 'c12a563333d3c3707be70754dc0e87c1cb58aa6333a87055bbcf9b524488dfb0'
        Expand-Archive -LiteralPath $cudaZip -DestinationPath $cudaFolder -Force
    }
    Write-Host "Local Whisper is ready in $target."
}
