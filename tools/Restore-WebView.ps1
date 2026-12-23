param([Parameter(Mandatory)][string]$Destination)
# Restore only the two managed libraries, x64 loader and notices from this SDK.
# The installed Edge WebView2 runtime is serviced separately by Windows.
$ErrorActionPreference = 'Stop'
$version = '1.0.2903.40'
$sha = 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
$cache = Join-Path (Split-Path -Parent $PSScriptRoot) '.build'
$file = Join-Path $cache "webview.$version.nupkg"
[void][IO.Directory]::CreateDirectory($cache)
if (!(Test-Path -LiteralPath $file)) {
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
    $temp = "$file.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $temp -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $sha) { throw 'Unexpected WebView2 package hash.' }
        [IO.File]::Move($temp,$file)
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}
if ((Get-FileHash -LiteralPath $file).Hash -ne $sha) { throw "Invalid WebView2 cache: $file" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[void][IO.Directory]::CreateDirectory($dir)
$files = @{
    'Microsoft.Web.WebView2.Core.dll' = 'lib/net462/Microsoft.Web.WebView2.Core.dll'
    'Microsoft.Web.WebView2.WinForms.dll' = 'lib/net462/Microsoft.Web.WebView2.WinForms.dll'
    'WebView2Loader.dll' = 'runtimes/win-x64/native/WebView2Loader.dll'
    'WebView2-LICENSE.txt' = 'LICENSE.txt'
    'WebView2-NOTICE.txt' = 'NOTICE.txt'
}
$package = [IO.Compression.ZipFile]::OpenRead($file)
try {
    foreach ($item in $files.GetEnumerator()) {
        $entry = $package.GetEntry($item.Value)
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $dir $item.Key),$true)
    }
} finally { $package.Dispose() }
