$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'Windows\pdf'
$runtime = Join-Path $target 'python.exe'
if (Test-Path -LiteralPath $runtime) {
    & $runtime -I -B -c "from pypdf import PdfReader" 2>$null
    if ($LASTEXITCODE -eq 0) { Write-Host 'PDF import is ready.'; return }
}

$scratch = Join-Path $PSScriptRoot ('.work\pdf-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $scratch 'runtime'
New-Item -ItemType Directory -Force -Path $stage | Out-Null
function Receive-PdfDependency($url, $file, $sha256) {
    & curl.exe --fail --location --connect-timeout 15 --max-time 120 --retry 2 --silent --show-error --output $file $url
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $file).Hash -ne $sha256) {
        throw 'Could not download and verify the bundled PDF reader.'
    }
}
try {
    Write-Host 'Preparing local PDF import...'
    $python = Join-Path $scratch 'python.zip'
    $reader = Join-Path $scratch 'pypdf.zip'
    Receive-PdfDependency 'https://www.python.org/ftp/python/3.13.17/python-3.13.17-embed-amd64.zip' $python '9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38'
    Receive-PdfDependency 'https://files.pythonhosted.org/packages/5b/ef/11ed995bd10a1632f7fea3da38ae8d42bc3ccc5b9969fe04d8620c844408/pypdf-7.1.1-py3-none-any.whl' $reader '04c5680d4b4cfa04ab505b09393fc949860c34a4dad6565284d11a2f5c3ce8b1'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($python, $stage)
    [IO.Compression.ZipFile]::ExtractToDirectory($reader, $stage)
    & (Join-Path $stage 'python.exe') -I -B -c "from pypdf import PdfReader"
    if ($LASTEXITCODE -ne 0) { throw 'The bundled PDF reader did not start.' }
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item -Path (Join-Path $stage '*') -Destination $target -Recurse -Force
    Write-Host 'PDF import is ready.'
} finally {
    if ((Resolve-Path -LiteralPath $scratch).Path -eq $scratch -and
        (Split-Path -Parent $scratch) -eq (Join-Path $PSScriptRoot '.work') -and
        !((Get-Item -LiteralPath $scratch).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
