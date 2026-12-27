# Preflight the actual public asset. -Online additionally compares anonymous
# GitHub metadata to this exact file. Neither mode creates or publishes a release.
param([switch]$Online)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$setup = Get-Item -LiteralPath (Join-Path $root 'Setup.exe')
$versionScript = Join-Path $root 'installer\Get-MafuVersion.ps1'
$release = & $versionScript
$version = & $versionScript -Binary
if ($setup.Attributes -band [IO.FileAttributes]::ReparsePoint -or
    $setup.Length -le 0 -or $setup.Length -gt 256MB) {
    throw 'Expected a regular Setup.exe of at most 256 MiB.'
}
$identity = [Reflection.AssemblyName]::GetAssemblyName($setup.FullName)
if ($identity.Name -cne 'MatouSetup' -or $identity.Version.ToString() -cne $version -or
    $setup.VersionInfo.FileVersion -cne $version) {
    throw "Setup.exe does not match the source version $release. Run tools\Package.ps1 first."
}
$tag = "v$release"
$digest = 'sha256:' + (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$repo = 'SHIMADAFINANCIER/ShyHorse-IME'
$result = [ordered]@{ Repository=$repo; Tag=$tag; File=$setup.FullName; Bytes=$setup.Length; Digest=$digest; PublishedMatch='not checked' }
if ($Online) {
    $api = "https://api.github.com/repos/$repo/releases/latest"
    $headers = @{ 'Accept'='application/vnd.github+json'; 'X-GitHub-Api-Version'='2026-03-10' }
    $before = [Net.ServicePointManager]::SecurityProtocol
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $reply = Invoke-WebRequest -Uri $api -Headers $headers -UserAgent 'ShyHorse-IME' -UseBasicParsing -TimeoutSec 20 -MaximumRedirection 0
    } finally {
        [Net.ServicePointManager]::SecurityProtocol = $before
    }
    if ($reply.StatusCode -ne 200 -or $reply.RawContentLength -gt 512KB) { throw 'Invalid GitHub response.' }
    $latest = $reply.Content | ConvertFrom-Json
    if ($latest.tag_name -cne $tag -or $latest.draft -ne $false -or $latest.prerelease -ne $false) {
        throw "Latest is not the expected stable release $tag."
    }
    $assets = @($latest.assets | Where-Object { $_.name -ceq 'Setup.exe' })
    if ($assets.Count -ne 1 -or $assets[0].state -cne 'uploaded' -or $assets[0].size -ne $setup.Length -or
        $assets[0].browser_download_url -ne "https://github.com/$repo/releases/download/$tag/Setup.exe" -or
        $assets[0].digest -ne $digest) {
        throw 'Published Setup.exe URL, state, size or SHA-256 mismatch.'
    }
    $result.PublishedMatch = 'yes'
}
[pscustomobject]$result
