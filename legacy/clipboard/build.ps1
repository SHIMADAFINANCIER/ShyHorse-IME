param([switch]$Test, [switch]$UiTest)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (-not (Test-Path -LiteralPath "$fx\csc.exe")) {
        $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    }
    $common = @('/nologo','/codepage:65001','/optimize+','/warn:4','/warnaserror+',
        '/r:System.Xaml.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
        '/r:System.Web.Extensions.dll',"/r:$fx\WPF\PresentationCore.dll",
        "/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll")
    function Invoke-MafuCompile([string[]]$options) {
        & "$fx\csc.exe" @common @options
        if ($LASTEXITCODE -ne 0) { throw "C# compilation failed." }
    }
    New-Item -ItemType Directory -Force -Path '.build' | Out-Null
    Invoke-MafuCompile @('/out:.build\MakeIcon.exe','..\..\tools\MakeIcon.cs')
    & '.\.build\MakeIcon.exe' '..\..\assets\ShyHorse.png' '.\.build\Mafu.ico'
    if ($LASTEXITCODE -ne 0) { throw "Icon build failed." }
    # Embed the same source tables that feed the Rime export. The finished
    # clipboard tool remains self-contained when copied out of .build.
    $engine = @(
        '/resource:..\..\lexicon\variants\中文替写词表.json,lexicon.json',
        '/resource:..\..\lexicon\variants\补充替写词表.tsv,variants.tsv',
        '/resource:..\..\lexicon\variants\保护词.txt,protected.txt',
        '/resource:..\..\lexicon\pinyin\拼音对照表.tsv,pinyin.tsv',
        '/resource:..\..\lexicon\pinyin\首字母.tsv,initials.tsv',
        'VariantEngine.cs'
    )
    $app = @('/resource:Main.xaml,Main.xaml','/resource:..\..\assets\ShyHorse.png,ShyHorse.png',
        '/win32icon:.build\Mafu.ico','/win32manifest:..\..\assets\App.manifest',
        'App.cs','WindowBridge.cs') + $engine
    Invoke-MafuCompile (@('/target:winexe','/out:.build\Mafu.exe') + $app)
    if ($Test) {
        Invoke-MafuCompile (@('/out:.build\EngineTests.exe') + $engine + 'tests\EngineTests.cs')
        & '.\.build\EngineTests.exe'
        if ($LASTEXITCODE -ne 0) { throw "Engine checks failed." }
        Invoke-MafuCompile (@('/target:exe','/out:.build\LayoutTests.exe','/main:LayoutTests') + $app + @('tests\LayoutTests.cs'))
        & '.\.build\LayoutTests.exe'
        if ($LASTEXITCODE -ne 0) { throw "Layout checks failed." }
    }
    if ($UiTest) {
        Invoke-MafuCompile @('/out:.build\PasteTest.exe',"/r:$fx\WPF\UIAutomationClient.dll","/r:$fx\WPF\UIAutomationTypes.dll",'tests\PasteTest.cs')
        & '.\.build\PasteTest.exe'
        if ($LASTEXITCODE -ne 0) { throw "UI checks failed." }
    }
    Get-Item -LiteralPath '.\.build\Mafu.exe' | Select-Object FullName,Length
}
finally { Pop-Location }
