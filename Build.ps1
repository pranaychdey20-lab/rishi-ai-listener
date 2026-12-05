param([switch]$Launch, [switch]$Verify)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$source = Join-Path $root 'platforms\windows'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Enable the .NET Framework 4.8 Windows feature first.' }

$output = Join-Path $root 'Windows'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$scratch = Join-Path $root '.work\windows'
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$previousTemp, $previousTmp = $env:TEMP, $env:TMP
$env:TEMP = $scratch
$env:TMP = $scratch
try {
    $packages = Join-Path $root 'tools\answer-packages'
    $webview = Join-Path $packages 'webview2\lib\net462'
    $katex = Join-Path $packages 'node_modules\katex\dist'
    $markdown = Join-Path $packages 'node_modules\markdown-it\dist\markdown-it.min.js'
    if (!(Test-Path -LiteralPath (Join-Path $webview 'Microsoft.Web.WebView2.Wpf.dll')) -or !(Test-Path -LiteralPath $markdown) -or !(Test-Path -LiteralPath (Join-Path $katex 'katex.min.js'))) {
        throw 'Run Setup-AnswerView.ps1 to download the local answer renderer.'
    }
    $references = @('System.Web.Extensions.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.Linq.dll','System.Xaml.dll','System.Net.Http.dll','System.Security.dll')
    $references += @('WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll') | ForEach-Object { Join-Path $wpf $_ }
    $references += @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll') | ForEach-Object { Join-Path $webview $_ }
    $sources = Get-ChildItem -LiteralPath $source -Filter '*.cs' | ForEach-Object FullName
    $exe = Join-Path $output 'Rishi.exe'
    $arguments = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',("/win32manifest:" + (Join-Path $source 'Margin.manifest')),("/resource:" + (Join-Path $source 'Theme.xaml') + ',Margin.Theme.xaml'))
    $arguments += "/win32icon:$root\assets\rishi.ico"
    $arguments += $references | ForEach-Object { "/reference:$_" }
    $arguments += "/resource:$root\shared\palette.json,Margin.Palette.json"
    $arguments += "/resource:$root\shared\assistant-prompt.txt,Margin.AssistantPrompt.txt"
    & $compiler @arguments "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Margin build failed.' }
    $renderer = Join-Path $output 'answer-view'
    $rendererKatex = Join-Path $renderer 'katex'
    $fonts = Join-Path $rendererKatex 'fonts'
    New-Item -ItemType Directory -Force -Path $fonts | Out-Null
    Copy-Item -Path (Join-Path $root 'shared\answer-view\*') -Destination $renderer -Force
    Copy-Item -LiteralPath $markdown -Destination $renderer -Force
    Copy-Item -LiteralPath (Join-Path $katex 'katex.min.js'),(Join-Path $katex 'katex.min.css') -Destination $rendererKatex -Force
    Copy-Item -Path (Join-Path $katex 'fonts\*.woff2') -Destination $fonts -Force
    Copy-Item -LiteralPath (Join-Path $packages 'node_modules\katex\LICENSE') -Destination (Join-Path $rendererKatex 'LICENSE') -Force
    Copy-Item -LiteralPath (Join-Path $packages 'node_modules\markdown-it\LICENSE') -Destination (Join-Path $renderer 'markdown-it.LICENSE') -Force
    Copy-Item -LiteralPath (Join-Path $webview 'Microsoft.Web.WebView2.Core.dll'),(Join-Path $webview 'Microsoft.Web.WebView2.Wpf.dll'),(Join-Path $packages 'webview2\runtimes\win-x64\native\WebView2Loader.dll') -Destination $output -Force
    Copy-Item -LiteralPath (Join-Path $root 'VERSION') -Destination (Join-Path $output 'version.txt') -Force
    Write-Host "Built $exe"
    if ($Verify) {
        $testDir = Join-Path $scratch 'verification'
        New-Item -ItemType Directory -Force -Path $testDir | Out-Null
        Copy-Item -LiteralPath $renderer -Destination $testDir -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $output 'WebView2Loader.dll') -Destination $testDir -Force
        $check = Join-Path $testDir 'WindowsUiCheck.exe'
        & $compiler @arguments "/out:$check" /main:Margin.WindowsUiCheck @sources (Join-Path $root 'tests\WindowsUiCheck.cs')
        if ($LASTEXITCODE -ne 0) { throw 'Could not compile the Windows UI check.' }
        $result = Start-Process -FilePath $check -ArgumentList "`"$testDir`" `"$output`"" -Wait -PassThru
        Get-Content -LiteralPath (Join-Path $testDir 'result.txt')
        if ($result.ExitCode -ne 0) { throw 'The Windows UI check failed.' }
    }
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
}
if ($Launch) { Start-Process -FilePath $exe }
