$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$weasel = Join-Path $root '.build\weasel'
if (!(Test-Path -LiteralPath (Join-Path $weasel 'rime.dll'))) {
    $weasel = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' -ErrorAction SilentlyContinue).WeaselRoot
    if (!$weasel) { throw 'Please install Weasel 0.18.0 or unpack its x64 files under .build\weasel.' }
}
$shared = Join-Path $weasel 'data'
$work = Join-Path $root ('.build\game-pipe-test-' + [Guid]::NewGuid().ToString('N'))
$user = Join-Path $work 'user'
$channel = [Guid]::NewGuid().ToString('N')
$utf8 = [Text.UTF8Encoding]::new($false)
New-Item -Path $user -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $weasel 'rime.dll') -Destination $work
& (Join-Path $root 'tools\ExportRime.ps1') -Destination $user -LegacyFixtures
$patch = "patch:`n  schema_list:`n    - schema: mafu`n"
[IO.File]::WriteAllText((Join-Path $user 'default.custom.yaml'), $patch, $utf8)
$filter = Join-Path $user 'lua\mafu_filter.lua'
$original = [IO.File]::ReadAllText($filter)
if (!$original.Contains('__MATOU_PIPE_KEY__')) { throw 'Candidate channel placeholder not found.' }
$test = Join-Path $work 'GamePipeTest.exe'
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /platform:x64 /codepage:65001 "/out:$test" (Join-Path $root 'src\candidates\CandidatePipe.cs') (Join-Path $PSScriptRoot 'GamePipeTest.cs')
if ($LASTEXITCODE) { throw 'GamePipeTest compilation failed.' }
Push-Location $work
try {
    foreach ($mode in 'enabled','disabled') {
        $content = if ($mode -eq 'enabled') { $original.Replace('__MATOU_PIPE_KEY__',$channel) } else { $original }
        [IO.File]::WriteAllText($filter,$content,$utf8)
        & $test $shared $user $channel $mode
        if ($LASTEXITCODE) { throw "GamePipeTest ($mode) failed with code $LASTEXITCODE." }
    }
    # Exercise the shipping dictionary in a fresh, isolated Rime directory.
    $liveLayout = Join-Path $work 'profile-layout'
    New-Item -ItemType Directory -Path $liveLayout | Out-Null
    & (Join-Path $root 'tools\ExportRime.ps1') -Destination $liveLayout
    [IO.File]::WriteAllText((Join-Path $liveLayout 'default.custom.yaml'), $patch, $utf8)
    $profileFilter = Join-Path $liveLayout 'lua\mafu_filter.lua'
    $data = [IO.File]::ReadAllText($profileFilter).Replace('__MATOU_PIPE_KEY__',$channel)
    [IO.File]::WriteAllText($profileFilter, $data, $utf8)
    & $test $shared $liveLayout $channel 'profile'
    if ($LASTEXITCODE) { throw "GamePipeTest (profile) failed with code $LASTEXITCODE." }
} finally { Pop-Location }
