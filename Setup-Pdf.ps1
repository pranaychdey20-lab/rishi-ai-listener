$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'tools\pdf'
$scratch = Join-Path $PSScriptRoot 'data\temp'
New-Item -ItemType Directory -Force -Path $target,$scratch | Out-Null
$env:TEMP = $scratch
$env:TMP = $scratch
& python -m pip install --disable-pip-version-check --no-cache-dir --target $target pypdf==7.1.1
if ($LASTEXITCODE -ne 0) { throw 'Could not download the local PDF reader.' }
