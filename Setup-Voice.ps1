param(
    [ValidateSet('Both', 'Sherpa', 'Whisper')][string]$Engine = 'Both',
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

function Get-VerifiedFile($Url, $Destination, $Algorithm, $Hash) {
    if ((Test-Path -LiteralPath $Destination) -and ((Get-FileHash -LiteralPath $Destination -Algorithm $Algorithm).Hash -eq $Hash)) { return }
    $partial = "$Destination.part"
    Write-Host "Downloading $([IO.Path]::GetFileName($Destination))"
    try {
        & curl.exe --fail --location --connect-timeout 12 --max-time 300 --retry 2 --silent --show-error --output $partial $Url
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
