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
        'LICENSE','README.md','分段输入说明.txt','assets/候选窗预览.png','assets/ShyHorse.png','Install-Mafu.ps1','Uninstall.exe',
        'installer/Common.ps1','installer/Get-MafuVersion.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'installer/Mafu.ico','installer/MafuControl.exe','installer/MafuControl32.exe','installer/MatouCandidates.exe',
        'installer/Microsoft.Web.WebView2.Core.dll','installer/Microsoft.Web.WebView2.WinForms.dll','installer/WebView2Loader.dll',
        'installer/WebView2-LICENSE.txt','installer/WebView2-NOTICE.txt',
        'rime/mafu.schema.yaml','rime/mafu_phrase.txt','rime/lua/mafu_filter.lua','rime/lua/mafu_engine.lua','rime/lua/mafu_data.lua'
    )
    $source = @(
        'LICENSE','README.md','分段输入说明.txt','.gitattributes','.gitignore',
        'assets/App.manifest','assets/候选窗预览.png','assets/ShyHorse.png','assets/ShyHorseNod.png','assets/ShyHorseLaugh.png',
        'installer/Install-Mafu.ps1','installer/Common.ps1',
        'installer/Get-MafuVersion.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'lexicon/pinyin/拼音对照表.tsv','lexicon/pinyin/首字母.tsv','lexicon/recommended.tsv',
        'src/rime/mafu.schema.yaml','src/rime/mafu_filter.lua','src/rime/rules/mafu_engine.lua',
        'src/rime/rules/match.lua','src/rime/rules/combine.lua','src/rime/rules/spelling.lua','src/rime/rules/segments.lua','src/rime/rules/user.lua',
        'src/candidates/CandidatePipe.cs','src/candidates/GameCandidates.cs','src/candidates/GameCandidateWindow.cs',
        'src/settings/ProfileCodec.cs','src/settings/ProfileStore.cs','src/settings/ProfileGlyphs-16.24.8485056.json',
        'src/settings/SettingsForm.cs','src/settings/Settings.html','src/settings/Settings.css','src/settings/Settings.js',
        'src/setup/LanguageProfile.cs','src/setup/RimeFiles.cs','src/setup/Confirm.cs','src/setup/Control.cs','src/setup/Uninstall.cs',
        'src/setup/Wizard.cs','src/setup/WizardPayload.cs','src/setup/WelcomeMotion.cs',
        'tests/rime/RimeTest.cs','tests/rime/RunRimeTest.ps1','tests/rime/RimeEngine.lua',
        'tests/candidates/GamePipeTest.cs','tests/candidates/Test-GamePipe.ps1','tests/candidates/GameWindowTest.cs',
        'tests/setup/NativeImeTest.cs','tests/setup/ProfileProbe.cs','tests/setup/RimeFilesTest.cs',
        'tests/setup/WizardTest.cs','tests/settings/ProfileTest.cs','tests/settings/SettingsTest.cs',
        'tools/Build-Installer.ps1','tools/ExportRime.ps1','tools/MakeIcon.cs','tools/Package.ps1',
        'tools/Export-Profile.ps1','tools/Restore-WebView.ps1'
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

    function Write-VerifiedArchive($stage, $entries) {
        $stream = [IO.File]::Create($stage)
        try {
            $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($name in $entries.Keys) {
                    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entries[$name], $name)
                }
            } finally { $zip.Dispose() }
        } finally { $stream.Dispose() }
        $test = [IO.Compression.ZipFile]::OpenRead($stage)
        try {
            foreach ($name in $entries.Keys) {
                $inputStream = $test.GetEntry($name).Open()
                try {
                    if ((Get-FileHash -InputStream $inputStream).Hash -ne (Get-FileHash -LiteralPath $entries[$name]).Hash) {
                        throw "ZIP verification failed: $name"
                    }
                } finally { $inputStream.Dispose() }
            }
            Write-Output "Verified all $($test.Entries.Count) files in $stage."
        } finally { $test.Dispose() }
    }

    Write-VerifiedArchive (Join-Path $PWD '.build\release.zip') $files
    & .\tools\Build-Installer.ps1 -Bundle
    $setup = Join-Path $PWD '.build\MatouSetup.exe'
    if ((Get-Item -LiteralPath $setup).VersionInfo.FileVersion -ne $binaryVersion) { throw 'Incorrect setup version' }
    & .\.build\tests\WizardTest.exe --verify-package $setup
    if ($LASTEXITCODE) { throw 'Embedded setup verification failed.' }
    $exe = "马头输入法-$release-Setup.exe"
    $zip = "马头输入法-$release.zip"
    $public = [ordered]@{ $exe = $setup }
    foreach ($name in 'README.md','LICENSE','分段输入说明.txt','assets/候选窗预览.png','assets/ShyHorse.png') {
        $public.Add($name, $files[$name])
    }
    foreach ($name in $source) { $public.Add("source/$name", $files["source/$name"]) }
    # The old clipboard tool's tables are optional test fixtures. Never embed
    # them in Setup.exe or deploy them as an alternate recommendation source.
    foreach ($name in 'lexicon/variants/中文替写词表.json','lexicon/variants/补充替写词表.tsv',
                      'lexicon/variants/保护词.txt','lexicon/phrases/mafu_phrase.txt') {
        $path = Join-Path $PWD $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { $public.Add("source/$name", $path) }
    }
    Write-VerifiedArchive (Join-Path $PWD '.build\distribution.zip') $public
    New-Item -Path 'dist' -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath $setup -Destination "dist\$exe" -Force
    Copy-Item -LiteralPath '.build\distribution.zip' -Destination "dist\$zip" -Force
    Get-Item -LiteralPath "dist\$exe","dist\$zip" | Select-Object FullName,Length
} finally { Pop-Location }
