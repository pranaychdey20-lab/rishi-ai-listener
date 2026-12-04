$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'tools\answer-packages'
$cache = Join-Path $root 'cache'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
$env:TEMP = $cache
$env:TMP = $cache
$package = Join-Path $root 'webview2'
$sdk = '1.0.3537.50'
if (!(Test-Path -LiteralPath (Join-Path $package 'lib\net462\Microsoft.Web.WebView2.Wpf.dll'))) {
    $archive = Join-Path $cache "webview2-$sdk.zip"
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$sdk/microsoft.web.webview2.$sdk.nupkg"
    & curl.exe --fail --location --max-time 90 --silent --show-error --output $archive $url
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the WebView2 SDK.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $package -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'dependencies\answer-renderer\package.json'),(Join-Path $PSScriptRoot 'dependencies\answer-renderer\package-lock.json') -Destination $root -Force
& npm.cmd ci --prefix $root --cache $cache --ignore-scripts --no-audit --no-fund
if ($LASTEXITCODE -ne 0) { throw 'Could not download the local answer renderer packages.' }
