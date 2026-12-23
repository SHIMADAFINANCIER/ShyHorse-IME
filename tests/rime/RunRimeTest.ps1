param(
    [string[]]$Pinyin = @('xialumeishan'),
    [ValidateRange(1,6)][int]$Index = 3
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
& (Join-Path $root 'tools\ExportRime.ps1') -Destination $user
$schema = 'mafu'
$patch = "patch:`n  schema_list:`n    - schema: $schema`n"
[IO.File]::WriteAllText((Join-Path $user 'default.custom.yaml'), $patch, [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $dll -Destination $work
$runner = Join-Path $work 'RimeTest.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$runner" (Join-Path $PSScriptRoot 'RimeTest.cs')
if ($LASTEXITCODE -ne 0) { throw 'RimeTest compilation failed.' }
Write-Output "Test workspace: $work"
Push-Location $work
try {
    & $runner $shared $user $schema $Index @Pinyin
    if ($LASTEXITCODE -ne 0) { throw "RimeTest exited with code $LASTEXITCODE." }
}
finally { Pop-Location }
