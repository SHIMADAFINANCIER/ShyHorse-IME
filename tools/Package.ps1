# Produce a self-contained release, including the corresponding source and build tools.
param([string]$CloudBaseUrl = '')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    & .\tools\Build-Installer.ps1 -CloudBaseUrl $CloudBaseUrl
    $package = Join-Path $PWD '.build\package'
    $release = & "$package\installer\Get-MafuVersion.ps1"
    $binaryVersion = & "$package\installer\Get-MafuVersion.ps1" -Binary

    # Only include explicitly listed files and the verified offline prerequisite.
    $runtime = @(
        'LICENSE','README.md','assets/候选窗预览.png','assets/ShyHorse.png','Install-Mafu.ps1','Uninstall.exe',
        'installer/Common.ps1','installer/Get-MafuVersion.ps1','installer/Get-WeaselInstaller.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'installer/Mafu.ico','installer/MafuControl.exe','installer/MafuControl32.exe','installer/MatouCandidates.exe',
        'installer/Microsoft.Web.WebView2.Core.dll','installer/Microsoft.Web.WebView2.WinForms.dll','installer/WebView2Loader.dll',
        'installer/WebView2-LICENSE.txt','installer/WebView2-NOTICE.txt',
        'rime/mafu.schema.yaml','rime/mafu_phrase.txt','rime/lua/mafu_filter.lua','rime/lua/mafu_engine.lua','rime/lua/mafu_data.lua'
    )
    $source = @(
        'LICENSE','README.md','.gitattributes','.gitignore',
        'docs/candidates.md','docs/third-party.md','docs/images/shyhorse.gif','docs/images/candidates.gif',
        'docs/images/custom-dictionary.gif',
        'assets/App.manifest','assets/候选窗预览.png','assets/ShyHorse.png','assets/ShyHorseNod.png','assets/ShyHorseLaugh.png',
        'assets/TutorialMenu.png','assets/TutorialNew.png','assets/TutorialLibrary.png','assets/TutorialPinyin.png',
        'assets/Alipay.jpg','assets/WeChat.jpg',
        'installer/Install-Mafu.ps1','installer/Common.ps1','installer/Get-WeaselInstaller.ps1',
        'installer/Get-MafuVersion.ps1','installer/Register-Mafu.ps1','installer/Remove-Mafu.ps1',
        'lexicon/pinyin/拼音对照表.tsv','lexicon/pinyin/首字母.tsv','lexicon/recommended.tsv',
        'src/rime/mafu.schema.yaml','src/rime/mafu_filter.lua','src/rime/rules/mafu_engine.lua',
        'src/rime/rules/match.lua','src/rime/rules/combine.lua','src/rime/rules/spelling.lua','src/rime/rules/segments.lua','src/rime/rules/user.lua',
        'src/candidates/CandidatePipe.cs','src/candidates/GameCandidates.cs','src/candidates/GameCandidateWindow.cs',
        'src/settings/ProfileCodec.cs','src/settings/ProfileStore.cs','src/settings/DictionaryTransfer.cs','src/settings/ProfileGlyphs-16.24.8485056.json',
        'src/settings/SettingsForm.cs','src/settings/Settings.html','src/settings/Settings.css','src/settings/Settings.js',
        'src/settings/QuickInput.js','src/settings/Tutorial.css','src/settings/Tutorial.js',
        'src/settings/CloudClient.cs','src/settings/Cloud.css','src/settings/Cloud.js','src/settings/ReleaseUpdates.cs',
        'src/settings/LibraryMerge.js','src/settings/MergeDialog.js','src/settings/MergeDialog.css',
        'tests/settings/LibraryMergeTest.js','tests/settings/MergeUiTest.cs',
        'tests/settings/CloudClientTest.cs','tests/settings/CloudUiTest.cs','tests/settings/ReleaseUpdatesTest.cs',
        'tools/Test-Release.ps1','tools/Build-CloudRelease.ps1','docs/updates.md','docs/cloud.md',
        'server/CloudApi.csproj','server/Program.cs','server/DictionaryDocument.cs','server/ShareStore.cs','server/Dockerfile',
        '.dockerignore','deploy/compose.yaml','deploy/cloud.sh','deploy/Bundle.ps1','deploy/.gitignore',
        'deploy/caddy/Caddyfile','deploy/mongo-init.js','deploy/Admin/Admin.csproj','deploy/Admin/Program.cs',
        'tests/cloud/Test-Cloud.ps1','tools/Preview-Cloud.ps1',
        'src/setup/LanguageProfile.cs','src/setup/RimeFiles.cs','src/setup/Confirm.cs','src/setup/Control.cs','src/setup/Uninstall.cs',
        'src/setup/Wizard.cs','src/setup/WizardPayload.cs','src/setup/WelcomeMotion.cs',
        'tests/rime/RimeTest.cs','tests/rime/RunRimeTest.ps1','tests/rime/RimeEngine.lua',
        'tests/candidates/GamePipeTest.cs','tests/candidates/Test-GamePipe.ps1','tests/candidates/GameWindowTest.cs',
        'tests/setup/NativeImeTest.cs','tests/setup/ProfileProbe.cs','tests/setup/RimeFilesTest.cs',
        'tests/setup/WizardTest.cs','tests/settings/ProfileTest.cs','tests/settings/DictionaryTransferTest.cs','tests/settings/SettingsTest.cs',
        'tools/Build-Installer.ps1','tools/ExportRime.ps1','tools/MakeIcon.cs','tools/Package.ps1',
        'tools/Export-Profile.ps1','tools/Restore-WebView.ps1'
    )
    $files = [ordered]@{}
    # Weasel has its own upstream version, verified by digest rather than the IME version.
    $weasel = & "$package\installer\Get-WeaselInstaller.ps1"
    $weaselName = Split-Path -Leaf $weasel
    $files.Add("installer/$weaselName", $weasel)
    foreach ($name in $runtime) {
        $path = Join-Path $package $name
        if ($name -like '*.exe' -and (Get-Item -LiteralPath $path).VersionInfo.FileVersion -ne $binaryVersion) {
            throw "Unexpected binary version: $name"
        }
        $files.Add($name, $path)
    }
    foreach ($name in $source) { $files.Add("source/$name", (Join-Path $PWD $name)) }

    # Keep a single copy of the GIFs. Only the archive's front page needs a
    # source/ prefix. The original source/README.md stays byte-for-byte intact.
    $readme = [IO.File]::ReadAllText($files['source/README.md'])
    $readme = $readme -creplace '(\]\(|src=")(?=(docs|src|lexicon|installer|vendor|tests|tools|server|deploy)(?:/|\)))', '${1}source/'
    $readme = $readme -creplace '\[([^\]]+)\]\(legacy/clipboard/?\)', '$1'
    [IO.File]::WriteAllText($files['README.md'], $readme, [Text.UTF8Encoding]::new($false))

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
    & .\.build\tests\WizardTest.exe --verify-package $setup .\.build\CloudBaseUrl.txt
    if ($LASTEXITCODE) { throw 'Embedded setup verification failed.' }
    & .\.build\tests\ReleaseUpdatesTest.exe $setup
    if ($LASTEXITCODE) { throw 'Setup update verification failed.' }
    $zip = "马头输入法-$release.zip"
    $public = [ordered]@{ 'Setup.exe' = $setup; 'Uninstall.exe' = $files['Uninstall.exe'] }
    foreach ($name in 'README.md','LICENSE','assets/候选窗预览.png','assets/ShyHorse.png') {
        $public.Add($name, $files[$name])
    }
    foreach ($name in $source) { $public.Add("source/$name", $files["source/$name"]) }
    # Keep the source tree rebuildable without putting a second copy inside Setup.exe.
    $public.Add("source/vendor/weasel/$weaselName", $weasel)
    # The old clipboard tool's tables are optional test fixtures. Never embed
    # them in Setup.exe or deploy them as an alternate recommendation source.
    foreach ($name in 'lexicon/variants/中文替写词表.json','lexicon/variants/补充替写词表.tsv',
                      'lexicon/variants/保护词.txt','lexicon/phrases/mafu_phrase.txt') {
        $path = Join-Path $PWD $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { $public.Add("source/$name", $path) }
    }
    $distribution = Join-Path $PWD '.build\distribution.zip'
    Write-VerifiedArchive $distribution $public

    # Keep the two launchers beside README.md. The ZIP and archived releases
    # (including same-version rebuilds) stay together under hidden dist.
    $dist = [IO.Directory]::CreateDirectory((Join-Path $PWD 'dist'))
    if ($dist.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected dist link.' }
    $dist.Attributes = $dist.Attributes -bor [IO.FileAttributes]::Hidden
    $latest = [IO.Directory]::CreateDirectory((Join-Path $dist.FullName 'latest'))
    if ($latest.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected dist/latest link.' }
    $targets = [ordered]@{
        (Join-Path $PWD 'Setup.exe') = $public['Setup.exe']
        (Join-Path $PWD 'Uninstall.exe') = $public['Uninstall.exe']
        (Join-Path $latest.FullName $zip) = $distribution
    }
    $previous = @(Get-ChildItem -LiteralPath $PWD -Force -File | Where-Object Name -Match '^(?:Setup|Uninstall|马头输入法-\d+\.\d+(?:\.\d+)?-Setup)\.exe$')
    $previous += @(Get-ChildItem -LiteralPath $latest.FullName -Force -File | Where-Object Name -Match '^马头输入法-\d+\.\d+(?:\.\d+)?\.zip$')
    # Check both generic filenames before moving anything. Reading the assembly
    # manifest does not execute a program already present in the checkout.
    foreach ($old in $previous) {
        if ($old.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected release link: $($old.FullName)" }
        if ($old.Extension -ne '.exe') { continue }
        $identity = [Reflection.AssemblyName]::GetAssemblyName($old.FullName)
        $ours = if ($old.Name -eq 'Uninstall.exe') {
            $identity.Name -eq 'Uninstall' -and $old.VersionInfo.ProductName -eq '马头输入法'
        } else {
            $identity.Name -eq 'MatouSetup'
        }
        if (!$ours) { throw "Refusing to replace an unrelated executable: $($old.FullName)" }
    }
    $archived = @{}
    $published = @()
    try {
        if ($previous.Count) {
            $archive = Join-Path $dist.FullName (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
            New-Item -ItemType Directory -Path $archive | Out-Null
            foreach ($old in $previous) {
                $backup = Join-Path $archive $old.Name
                [IO.File]::Move($old.FullName, $backup)
                $archived[$backup] = $old.FullName
            }
        }
        foreach ($path in $targets.Keys) {
            [IO.File]::Copy($targets[$path], $path)
            $published += $path
            if ((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $targets[$path]).Hash) {
                throw "Published file verification failed: $path"
            }
        }
    } catch {
        # Restore the whole previous release if any file failed verification.
        foreach ($path in $published) { [IO.File]::Delete($path) }
        foreach ($backup in $archived.Keys) { [IO.File]::Move($backup, $archived[$backup]) }
        throw
    }
    Get-Item -LiteralPath $published | Select-Object FullName,Length
} finally { Pop-Location }
