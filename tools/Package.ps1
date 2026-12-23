# Produce a self-contained release, including the corresponding source and build tools.
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    & .\tools\Build-Installer.ps1
    $package = Join-Path $PWD '.build\package'
    $release = & "$package\installer\Get-MafuVersion.ps1"
    $binaryVersion = & "$package\installer\Get-MafuVersion.ps1" -Binary

    # Use explicit paths so local data, downloaded installers and test output cannot enter the ZIP.
    $runtime = @(
        'LICENSE','README.md','分段输入说明.txt','assets/候选窗预览.png','assets/ShyHorse.png','安装马头输入法.cmd','Install-Mafu.ps1','Uninstall.exe',
        'installer/Common.ps1','installer/Get-MafuVersion.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'installer/Mafu.ico','installer/MafuControl.exe','installer/MafuControl32.exe','installer/MatouCandidates.exe',
        'rime/mafu.schema.yaml','rime/mafu_phrase.txt','rime/lua/mafu_filter.lua','rime/lua/mafu_engine.lua','rime/lua/mafu_data.lua'
    )
    $source = @(
        'LICENSE','README.md','分段输入说明.txt','.gitattributes','.gitignore',
        'assets/App.manifest','assets/Horse.xaml','assets/候选窗预览.png','assets/ShyHorse.png','assets/ShyHorse-small.png',
        'installer/安装马头输入法.cmd','installer/Install-Mafu.ps1','installer/Common.ps1',
        'installer/Get-MafuVersion.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'lexicon/variants/中文替写词表.json','lexicon/variants/补充替写词表.tsv','lexicon/variants/保护词.txt',
        'lexicon/pinyin/拼音对照表.tsv','lexicon/pinyin/首字母.tsv','lexicon/phrases/mafu_phrase.txt',
        'src/rime/mafu.schema.yaml','src/rime/mafu_filter.lua','src/rime/rules/mafu_engine.lua',
        'src/rime/rules/match.lua','src/rime/rules/combine.lua','src/rime/rules/spelling.lua','src/rime/rules/segments.lua',
        'src/candidates/CandidatePipe.cs','src/candidates/GameCandidates.cs','src/candidates/GameCandidateWindow.cs',
        'src/setup/LanguageProfile.cs','src/setup/RimeFiles.cs','src/setup/Confirm.cs','src/setup/Control.cs','src/setup/Uninstall.cs',
        'tests/rime/RimeTest.cs','tests/rime/RunRimeTest.ps1','tests/rime/RimeEngine.lua',
        'tests/candidates/GamePipeTest.cs','tests/candidates/Test-GamePipe.ps1','tests/candidates/GameWindowTest.cs',
        'tests/setup/NativeImeTest.cs','tests/setup/ProfileProbe.cs','tests/setup/RimeFilesTest.cs',
        'tools/Build-Installer.ps1','tools/ExportRime.ps1','tools/MakeIcon.cs','tools/Package.ps1'
    )
    $files = [ordered]@{}
    foreach ($name in $runtime) {
        $path = Join-Path $package $name
        if ($name -like '*.exe' -and (Get-Item -LiteralPath $path).VersionInfo.FileVersion -ne $binaryVersion) {
            throw "Unexpected binary version: $name"
        }
        $files.Add($name, $path)
    }
    foreach ($name in $source) { $files.Add("source/$name", (Join-Path $PWD $name)) }

    $stage = Join-Path $PWD '.build\release.zip'
    $bundle = Join-Path $PWD "dist\马头输入法-$release.zip"
    New-Item -Path 'dist' -ItemType Directory -Force | Out-Null
    $stream = [IO.File]::Create($stage)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in $files.Keys) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $files[$name], $name)
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }

    $test = [IO.Compression.ZipFile]::OpenRead($stage)
    try {
        foreach ($name in $files.Keys) {
            $inputStream = $test.GetEntry($name).Open()
            try {
                if ((Get-FileHash -InputStream $inputStream).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash) {
                    throw "ZIP verification failed: $name"
                }
            } finally { $inputStream.Dispose() }
        }
        Write-Output "Verified all $($test.Entries.Count) files in ZIP."
    } finally { $test.Dispose() }
    Copy-Item -LiteralPath $stage -Destination $bundle -Force
    Get-Item -LiteralPath $bundle | Select-Object FullName,Length
} finally { Pop-Location }
