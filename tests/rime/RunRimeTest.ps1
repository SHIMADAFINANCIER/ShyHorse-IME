param(
    [string[]]$Pinyin = @('xialumeishan'),
    [ValidateRange(1,6)][int]$Index = 3,
    [switch]$Recommended,
    [switch]$SingleOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$weasel = Join-Path $root '.build\weasel'
if (!(Test-Path -LiteralPath (Join-Path $weasel 'rime.dll'))) {
    $weasel = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' -ErrorAction SilentlyContinue).WeaselRoot
    if (!$weasel) { throw 'Please install Weasel 0.18.0 or unpack its x64 files under .build\weasel.' }
}
$dll = Join-Path $weasel 'rime.dll'
$shared = Join-Path $weasel 'data'
if (-not (Test-Path -LiteralPath $dll) -or -not (Test-Path -LiteralPath $shared)) {
    throw 'The extracted x64 Weasel distribution is required in .build\weasel.'
}
$work = Join-Path $root ('.build\rime-test-' + [Guid]::NewGuid().ToString('N'))
$user = Join-Path $work 'user'
New-Item -Path $user -ItemType Directory -Force | Out-Null
if ($SingleOnly) {
    & (Join-Path $root 'tools\ExportRime.ps1') -Destination $user
    if (!$PSBoundParameters.ContainsKey('Pinyin')) { $Pinyin = @() }
} else {
    & (Join-Path $root 'tools\ExportRime.ps1') -Destination $user -LegacyFixtures
}
$schema = 'mafu'
$patch = "patch:`n  schema_list:`n    - schema: $schema`n"
[IO.File]::WriteAllText((Join-Path $user 'default.custom.yaml'), $patch, [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $dll -Destination $work
$runner = Join-Path $work 'RimeTest.exe'
$extra = @()
if ($Recommended -or $SingleOnly) {
    # Use the same exporter, settings codec and store as a first installation.
    $profile = Join-Path $work 'profile'
    & (Join-Path $root 'tools\Export-Profile.ps1') -Destination $profile
    $extra = @('/define:RECOMMENDED', '/r:System.Web.Extensions.dll',
        "/resource:$profile\recommended.json,recommended.json", "/resource:$profile\glyphs.json,glyphs.json",
        (Join-Path $root 'src\settings\ProfileCodec.cs'), (Join-Path $root 'src\settings\ProfileStore.cs'))
    if ($SingleOnly) { $extra += '/define:SINGLE_ONLY' }
}
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$runner" @extra (Join-Path $PSScriptRoot 'RimeTest.cs')
if ($LASTEXITCODE -ne 0) { throw 'RimeTest compilation failed.' }
Write-Output "Test workspace: $work"
Push-Location $work
try {
    & $runner $shared $user $schema $Index @Pinyin
    if ($LASTEXITCODE -ne 0) { throw "RimeTest exited with code $LASTEXITCODE." }
    if ($SingleOnly) {
        # Replace the five scheme files in this disposable user directory,
        # then let a fresh Rime process rebuild and reopen its learning data.
        & (Join-Path $root 'tools\ExportRime.ps1') -Destination $user
        & $runner $shared $user $schema --verify-learning
        if ($LASTEXITCODE -ne 0) { throw "Pinyin redeployment test exited with code $LASTEXITCODE." }
    }
}
finally { Pop-Location }
