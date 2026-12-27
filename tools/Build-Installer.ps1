param([switch]$Bundle, [string]$CloudBaseUrl = '')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $standard = @('/nologo','/warnaserror+','/codepage:65001','/optimize+','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll')
    function Build-MafuBinary([string[]]$Options) {
        & "$fx\csc.exe" @standard @Options
        if ($LASTEXITCODE) { throw "C# build failed" }
    }
    $common = @('/win32icon:.build\package\installer\Mafu.ico','/win32manifest:.build\Matou.manifest')
    $art = @('/resource:.build\package\installer\Mafu.ico,Mafu.ico','/resource:assets\ShyHorse.png,ShyHorse.png')
    $wizard = $common + $art + @('/platform:x64','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll',
        '.build\MatouVersion.cs','src\setup\Confirm.cs','src\setup\Wizard.cs','src\setup\WizardPayload.cs','src\setup\WelcomeMotion.cs')
    $motion = @('/resource:assets\ShyHorseNod.png,ShyHorseNod.png','/resource:assets\ShyHorseLaugh.png,ShyHorseLaugh.png')
    if ($Bundle) {
        # Package.ps1 has just verified every file in this exact archive.
        Build-MafuBinary (@('/target:winexe','/main:Mafu.Setup.SetupWizard',
            '/resource:.build\release.zip,payload.zip','/out:.build\MatouSetup.exe') + $motion + $wizard)
        return
    }
    # Only .build/package mirrors the installed layout. Compile tools and tests outside it.
    $weasel = & .\installer\Get-WeaselInstaller.ps1 -Directory (Join-Path $PWD 'vendor\weasel')
    $package = Join-Path $PWD '.build\package'
    $setup = Join-Path $package 'installer'
    New-Item -ItemType Directory -Force -Path $setup, '.build\tests', "$package\assets" | Out-Null
    # This public origin is embedded as data. A web message or an imported
    # dictionary must never decide where a user's upload goes.
    if ($CloudBaseUrl) {
        $uri = $CloudBaseUrl -as [Uri]
        if (!$uri -or !$uri.IsAbsoluteUri -or !$uri.IsWellFormedOriginalString() -or
            $uri.Scheme -ne 'https' -or $uri.HostNameType -ne 'Dns' -or
            $uri.IsLoopback -or !$uri.Host.Contains('.') -or
            $CloudBaseUrl.TrimEnd('/') -ne $uri.GetLeftPart([UriPartial]::Authority) -or
            $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
            throw 'CloudBaseUrl 只能填写 HTTPS 域名，不可包含路径、凭据或参数。'
        }
        $CloudBaseUrl = $uri.GetLeftPart([UriPartial]::Authority)
    } else {
        Write-Warning '本次未配置词条广场。公开发布前请使用 -CloudBaseUrl 指定已部署的 HTTPS 地址。'
    }
    [IO.File]::WriteAllText((Join-Path $PWD '.build\CloudBaseUrl.txt'), $CloudBaseUrl + "`n", [Text.UTF8Encoding]::new($false))
    # Installation only. Do not add this installer to the registered application files.
    Copy-Item -LiteralPath $weasel, 'installer\Get-WeaselInstaller.ps1' -Destination $setup -Force
    & .\tools\ExportRime.ps1 -Destination "$package\rime"
    & .\tools\Export-Profile.ps1 -Destination '.build\profile'
    & .\tools\Restore-WebView.ps1 -Destination $setup
    Copy-Item -Path "$setup\*WebView2*.dll" -Destination '.build\tests' -Force
    Copy-Item -LiteralPath 'installer\Install-Mafu.ps1','LICENSE','README.md' -Destination $package -Force
    Copy-Item -LiteralPath 'assets\候选窗预览.png','assets\ShyHorse.png' -Destination "$package\assets" -Force
    foreach ($script in 'Common','Get-MafuVersion','Register-Mafu','Remove-Mafu') {
        Copy-Item -LiteralPath "installer\$script.ps1" -Destination $setup -Force
    }
    Build-MafuBinary @('/out:.build\IconGen.exe','/r:System.Xaml.dll',"/r:$fx\WPF\WindowsBase.dll","/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll",'tools\MakeIcon.cs')
    & .\.build\IconGen.exe .\assets\ShyHorse.png .\.build\package\installer\Mafu.ico
    if ($LASTEXITCODE) { throw 'Icon build failed' }
    $binaryVersion = & .\.build\package\installer\Get-MafuVersion.ps1 -Binary
    $attribute = '[assembly: System.Reflection.AssemblyVersion("' + $binaryVersion + '")]'
    Set-Content -LiteralPath '.build\MatouVersion.cs' -Encoding ASCII -Value $attribute
    # The legacy clipboard app uses the original manifest unchanged.
    [xml]$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath 'assets\App.manifest'
    $manifest.assembly.assemblyIdentity.version = $binaryVersion
    $manifest.Save((Join-Path $PWD '.build\Matou.manifest'))
    $control = @('.build\MatouVersion.cs','src\setup\LanguageProfile.cs','src\setup\RimeFiles.cs','src\setup\Control.cs')
    $profile = @('/resource:.build\profile\recommended.json,recommended.json','/resource:.build\profile\glyphs.json,glyphs.json',
        'src\settings\ProfileCodec.cs','src\settings\ProfileStore.cs','src\settings\DictionaryTransfer.cs')
    $panel = $art + $profile + @('.build\MatouVersion.cs','src\candidates\CandidatePipe.cs','src\candidates\GameCandidateWindow.cs',
        '/r:System.Net.Http.dll','src\settings\ReleaseUpdates.cs','src\settings\CloudClient.cs',
        '/resource:.build\CloudBaseUrl.txt,CloudBaseUrl.txt',
        '/resource:src\settings\Cloud.css,Cloud.css','/resource:src\settings\Cloud.js,Cloud.js',
        '/resource:src\settings\LibraryMerge.js,LibraryMerge.js',
        '/resource:src\settings\MergeDialog.js,MergeDialog.js','/resource:src\settings\MergeDialog.css,MergeDialog.css',
        'src\candidates\GameCandidates.cs','src\settings\SettingsForm.cs',"/r:$setup\Microsoft.Web.WebView2.Core.dll",
        "/r:$setup\Microsoft.Web.WebView2.WinForms.dll",'/resource:src\settings\Settings.html,Settings.html',
        '/resource:src\settings\Settings.css,Settings.css','/resource:src\settings\Settings.js,Settings.js',
        '/resource:src\settings\QuickInput.js,QuickInput.js',
        '/resource:src\settings\Tutorial.css,Tutorial.css','/resource:src\settings\Tutorial.js,Tutorial.js',
        '/resource:assets\TutorialMenu.png,TutorialMenu.png','/resource:assets\ShyHorseLaugh.png,ShyHorseLaugh.png',
        '/resource:assets\TutorialLibrary.png,TutorialLibrary.png','/resource:assets\TutorialPinyin.png,TutorialPinyin.png',
        '/resource:assets\TutorialNew.png,TutorialNew.png',
        '/resource:assets\Alipay.jpg,Alipay.jpg','/resource:assets\WeChat.jpg,WeChat.jpg',
        '/resource:docs\images\shyhorse.gif,shyhorse.gif')
    Build-MafuBinary ($common + @('/platform:x64','/out:.build\package\installer\MafuControl.exe') + $control)
    Build-MafuBinary ($common + @('/platform:x86','/out:.build\package\installer\MafuControl32.exe') + $control)
    Build-MafuBinary (@('/target:winexe','/main:Uninstall','/out:.build\package\Uninstall.exe') + $wizard + 'src\setup\Uninstall.cs')
    Build-MafuBinary (@('/main:WizardTest','/out:.build\tests\WizardTest.exe') + $motion + $wizard + 'tests\setup\WizardTest.cs')
    Build-MafuBinary ($common + @('/platform:x64','/target:winexe','/out:.build\package\installer\MatouCandidates.exe') + $panel)
    Build-MafuBinary ($common + @('/platform:x64','/main:GameWindowTest','/out:.build\tests\GameWindowTest.exe') + $panel + 'tests\candidates\GameWindowTest.cs')
    Build-MafuBinary ($common + @('/platform:x64','/main:Matou.SettingsTest','/out:.build\tests\SettingsTest.exe') + $panel + 'tests\settings\SettingsTest.cs')
    foreach ($name in 'CloudClientTest','CloudUiTest','MergeUiTest','ReleaseUpdatesTest') {
        Build-MafuBinary ($common + @('/platform:x64',"/main:Matou.$name","/out:.build\tests\$name.exe") + $panel + "tests\settings\$name.cs")
    }
    & .\.build\tests\CloudClientTest.exe
    if ($LASTEXITCODE) { throw 'Cloud dictionary tests failed' }
    & .\.build\tests\ReleaseUpdatesTest.exe
    if ($LASTEXITCODE) { throw 'Release metadata tests failed' }
    Build-MafuBinary (@('/platform:x64','/main:Matou.ProfileTest','/out:.build\tests\ProfileTest.exe') + $profile +
        @('tests\settings\ProfileTest.cs','tests\settings\DictionaryTransferTest.cs'))
    & .\.build\tests\ProfileTest.exe
    if ($LASTEXITCODE) { throw 'Profile tests failed' }
    Build-MafuBinary @('/platform:x64','/out:.build\tests\ProfileProbe.exe','src\setup\LanguageProfile.cs','tests\setup\ProfileProbe.cs')
    Build-MafuBinary @('/platform:x86','/out:.build\tests\ProfileProbe32.exe','src\setup\LanguageProfile.cs','tests\setup\ProfileProbe.cs')
    Build-MafuBinary @('/platform:x64','/out:.build\tests\MafuNativeTest.exe','tests\setup\NativeImeTest.cs')
    Build-MafuBinary @('/out:.build\tests\RimeFilesTest.exe','src\setup\RimeFiles.cs','tests\setup\RimeFilesTest.cs')
    & .\.build\tests\RimeFilesTest.exe
    if ($LASTEXITCODE) { throw 'Cleanup tests failed' }
    foreach ($script in Get-ChildItem -LiteralPath '.\installer' -Filter '*.ps1') {
        $syntax = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($script.FullName,[ref]$null,[ref]$syntax)
        if ($syntax) { throw $syntax[0] }
    }
} finally { Pop-Location }
