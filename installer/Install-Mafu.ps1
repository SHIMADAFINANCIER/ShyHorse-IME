[CmdletBinding()]
param(
    [switch]$InstallWeasel,
    [switch]$Remove,
    [switch]$CheckOnly,
    [switch]$Wizard,
    [switch]$EmptyProfile,
    [switch]$NoStartup
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$source = Join-Path $PSScriptRoot 'rime'
if (!(Test-Path -LiteralPath $source)) { throw '请使用完整的马头输入法安装程序。' }
. (Join-Path $PSScriptRoot 'installer\Common.ps1')
trap {
    if (!$Wizard) { throw }
    Write-MafuFailure $_.Exception.Message ([guid]::Empty)
    exit 1
}
function Write-MafuStage([int]$value, [string]$text) {
    if ($Wizard) { Write-Output "MAFU_STAGE $value $text" }
    else { Write-Output $text }
}
$version = '0.18.0.0'
$file = "weasel-$version-installer.exe"
$url = "https://github.com/rime/weasel/releases/download/0.18.0/$file"
$sha = 'F2EEBDC008DF4516A3392FB581885974A1AF4A66AEF8609BBDC9F7910B9943A8'
$rel = @('mafu.schema.yaml','mafu_phrase.txt','lua\mafu_filter.lua','lua\mafu_engine.lua','lua\mafu_data.lua')
$encoding = [Text.UTF8Encoding]::new($false, $true)
$patchLine = '  "schema_list/@before 0": { schema: mafu }  # mafu-profile'
$defaultPatch = "patch:" + [Environment]::NewLine + $patchLine + [Environment]::NewLine
# The 0.18.0 Windows bundle references quick5 in its default list but does
# not ship that schema. For a new installation only, list the bundled ones.
$freshPatch = @'
patch:
  schema_list:
    - schema: mafu  # mafu-profile
    - schema: luna_pinyin_simp
    - schema: luna_pinyin
    - schema: bopomofo
    - schema: cangjie5
    - schema: stroke
    - schema: terra_pinyin
'@
$freshPatch = $freshPatch.Replace("`r`n","`n") + "`n"

function Get-MafuWeaselRoot {
    foreach ($path in @('HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel', 'HKLM:\SOFTWARE\Rime\Weasel')) {
        $settings = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
        foreach ($value in @($settings.WeaselRoot,$settings.InstallDir)) {
            if ($value -and (Test-Path -LiteralPath (Join-Path $value 'WeaselDeployer.exe'))) { return $value }
        }
    }
    return $null
}

function Get-MafuChannel($manifest) {
    if ($manifest.channel -is [string] -and $manifest.channel -cmatch '\A[0-9a-f]{32}\z') {
        return $manifest.channel
    }
    # The pipe name belongs to this Rime profile, not the shared program dir.
    return [Guid]::NewGuid().ToString('N')
}

# Stage the five scheme files, stamp and default patch beside their targets.
# Replacing rather than truncating protects other names for a hard-linked file.
$changes = [Collections.Generic.List[object]]::new()
function Write-MafuFile([string]$dest, [byte[]]$bytes, [string]$previous) {
    $temp = $dest + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    $backup = $temp + '.original'
    $stream = [IO.File]::Open($temp, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try {
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
        $hash = (Get-FileHash -LiteralPath $temp).Hash
        Assert-MafuLocation $dest
        if ($previous) {
            if ((Get-FileHash -LiteralPath $dest).Hash -ne $previous) { throw "配置已变化，已停止更新。$dest" }
            [IO.File]::Replace($temp, $dest, $backup)
        } else {
            [IO.File]::Move($temp, $dest)
        }
        $changes.Add([pscustomobject]@{path=$dest; backup=$backup; hash=$hash})
        return $hash
    } finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
    }
}

function Invoke-MafuDeploy([string]$folder) {
    $program = Join-Path $folder 'WeaselDeployer.exe'
    $proc = Start-Process -FilePath $program -WorkingDirectory $folder -ArgumentList '/deploy' -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(120000)) { throw '小狼毫仍在部署。请等到托盘图标恢复正常后再检查。' }
    if ($proc.ExitCode -ne 0) { throw "小狼毫部署未成功，返回值 $($proc.ExitCode)。请检查小狼毫的部署日志。" }
}

function Install-MafuHost {
    $cache = Join-Path $PSScriptRoot '.build'
    $setup = Join-Path $cache $file
    if (!(Test-Path -LiteralPath $setup)) {
        New-Item -Path $cache -ItemType Directory -Force | Out-Null
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-MafuStage 18 '正在从 Rime 官方 GitHub 下载小狼毫 0.18.0…'
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $setup -TimeoutSec 150
    }
    if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne $sha) {
        throw "安装包与官方发行文件的校验值不同，已停止。请检查 $setup"
    }
    Write-MafuStage 25 '已校验官方安装包。正在安装小狼毫…'
    $proc = Start-Process -FilePath $setup -ArgumentList '/S' -WorkingDirectory "$env:SystemRoot\System32" -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(180000)) { throw '小狼毫安装尚未结束。请等待安装结束后再运行本脚本。' }
    if ($proc.ExitCode -ne 0) { throw "小狼毫安装没有完成，返回值 $($proc.ExitCode)。" }
}

if (![Environment]::Is64BitProcess) { throw '请使用 64 位 Windows 安装程序。' }
if ($Remove) {
    if ($InstallWeasel) { throw '不能同时安装和移除。' }
    if (!$CheckOnly -and (Test-Path -LiteralPath $MafuUninstall -PathType Leaf)) {
        Start-Process -FilePath $MafuUninstall -WorkingDirectory "$env:SystemRoot\System32"
    }
    return
}
Write-MafuStage 12 '正在检查输入法和安装组件'
$install = Get-MafuWeaselRoot
$mafuVersion = & (Join-Path $PSScriptRoot 'installer\Get-MafuVersion.ps1')
foreach ($item in $rel) {
    if (!(Test-Path -LiteralPath (Join-Path $source $item) -PathType Leaf)) { throw "缺少文件 $item" }
}
foreach ($fileName in $MafuPayload) {
    $dir = if ($fileName -eq 'Uninstall.exe') { $PSScriptRoot } else { Join-Path $PSScriptRoot 'installer' }
    if (!(Test-Path -LiteralPath (Join-Path $dir $fileName) -PathType Leaf)) { throw "缺少组件 $fileName" }
}
$filterSource = [IO.File]::ReadAllText((Join-Path $source 'lua\mafu_filter.lua'), $encoding)
if (!$filterSource.Contains('__MATOU_PIPE_KEY__')) { throw '输入法候选配置与安装包版本不匹配。' }
if ($CheckOnly) {
    Write-Output ("马头输入法版本  " + $mafuVersion)
    Write-Output ("小狼毫目录  " + $install)
    Write-Output ("方案目录  " + (Get-MafuUserPath))
    Write-Output ("方案文件  " + $rel.Count)
    return
}
Assert-MafuLocation $MafuRoot
Assert-MafuLocation $MafuState
$previousApp = $null
if (Test-Path -LiteralPath $MafuState) {
    $previousApp = Get-Content -LiteralPath $MafuState -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($previousApp.owner -ne $MafuSid) { throw '安装记录属于其他 Windows 账户。' }
}
Assert-MafuUserPath $previousApp
$fresh = !$install -and !(Test-Path -LiteralPath (Get-MafuUserPath))
if (!$install -and $InstallWeasel) {
    Install-MafuHost
    $install = Get-MafuWeaselRoot
    Assert-MafuUserPath $previousApp
}
if (!$install) { throw '未检测到小狼毫。请先安装小狼毫 0.18.0 或运行马头输入法安装向导。' }
Write-MafuStage 35 '正在检查现有配置和用户词库'
$userDir = Get-MafuUserPath
$custom = Join-Path $userDir 'default.custom.yaml'
$hasCustom = Test-Path -LiteralPath $custom
$customHash = if ($hasCustom) { (Get-FileHash -LiteralPath $custom).Hash }
$old = if ($hasCustom) { [IO.File]::ReadAllText($custom, $encoding) } else { '' }
$stamp = Join-Path $userDir 'mafu-installed.json'
$stampHash = if (Test-Path -LiteralPath $stamp) { (Get-FileHash -LiteralPath $stamp).Hash }
$owned = if (Test-Path -LiteralPath $stamp) { Get-Content -LiteralPath $stamp -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
if ($owned) {
    Write-Output ("检测到马头输入法 {0}，正在原地更新到 {1}，无需先卸载。" -f $owned.version, $mafuVersion)
}
$next = $old
if (!$old.Contains('# mafu-profile') -and $old -notmatch '(?m)schema:\s*[''"]?mafu\b') {
    if (($fresh -or $install -like '*weasel-0.18.0') -and [string]::IsNullOrWhiteSpace($old)) { $next = $freshPatch }
    elseif ([string]::IsNullOrWhiteSpace($old)) { $next = $defaultPatch }
    elseif ($old -match '(?m)^patch:[ \t]*(?:#[^\n]*)?\r?$' -and $old -notmatch '(?m)^[^ \t\r\n#][^\n]*\r?\n(?=[^\s#])' -and $old -notmatch 'schema_list/@before 0') {
        # Insert within "patch" and use that mapping's own indentation.
        $match = [regex]::Match($old, '(?m)^patch:[ \t]*(?:#[^\n]*)?\r?\n')
        if (!$match.Success) { throw '请在既有 default.custom.yaml 的 patch 下手工加入马头输入法。' }
        $indent = [regex]::Match($old.Substring($match.Index + $match.Length), '(?m)^( +)\S').Groups[1].Value
        if (!$indent) { $indent = '  ' }
        $next = $old.Insert($match.Index + $match.Length, $indent + $patchLine.TrimStart() + [Environment]::NewLine)
    } else {
        throw '检测到已有的复杂 Rime 配置，原配置保持不变。请按说明手动把马头输入法加入方案列表。'
    }
}

$prior = @{}
foreach ($item in $rel) {
    $dest = Join-Path $userDir $item
    Assert-MafuLocation $dest
    if (Test-Path -LiteralPath $dest) {
        $prior[$item] = (Get-FileHash -LiteralPath $dest).Hash
        if (!$owned -or $prior[$item] -ne $owned.hashes.$item) {
            throw "已有同名文件或文件经过本地修改，已保留它。请先检查 $dest"
        }
    }
}
if ($previousApp) { Stop-MafuCandidates }
$deployed = $false
try {
    Write-MafuStage 45 '正在更新马头输入方案'
    [void][IO.Directory]::CreateDirectory((Join-Path $userDir 'lua'))
    $channel = Get-MafuChannel $owned
    $hashes = [ordered]@{}
    foreach ($item in $rel) {
        if ($item -eq 'lua\mafu_filter.lua') {
            $bytes = $encoding.GetBytes($filterSource.Replace('__MATOU_PIPE_KEY__', $channel))
        } else {
            $bytes = [IO.File]::ReadAllBytes((Join-Path $source $item))
        }
        $hashes[$item] = Write-MafuFile (Join-Path $userDir $item) $bytes $prior[$item]
    }
    $created = if ($owned) { $owned.created } else { !$hasCustom }
    $wasEmpty = if ($owned) { $owned.wasEmpty } else { $old.Length -eq 0 }
    $record = [ordered]@{version=$mafuVersion; created=$created; wasEmpty=$wasEmpty; hashes=$hashes; channel=$channel}
    $json = $record | ConvertTo-Json -Depth 4
    [void](Write-MafuFile $stamp $encoding.GetBytes($json) $stampHash)
    if ($next -cne $old) {
        $content = $encoding.GetBytes($next)
        if ($hasCustom) {
            $backupPath = Join-Path $userDir ('default.custom.yaml.before-mafu-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
            [IO.File]::Copy($custom, $backupPath, $false)
            $before = [IO.File]::ReadAllBytes($backupPath)
            if ($before.Length -ge 3 -and $before[0] -eq 239 -and $before[1] -eq 187 -and $before[2] -eq 191) {
                $content = [Text.Encoding]::UTF8.GetPreamble() + $content
            }
        }
        [void](Write-MafuFile $custom $content $customHash)
    }
    Write-MafuStage 56 '正在部署小狼毫，请稍候'
    $deployed = $true
    Invoke-MafuDeploy $install
    $profile = Join-Path $userDir 'build\mafu.schema.yaml'
    $list = Join-Path $userDir 'build\default.yaml'
    $deployedVersion = '^  version: ["'']?' + [regex]::Escape($mafuVersion) + '["'']?\s*$'
    if (!(Test-Path -LiteralPath $profile) -or !(Test-Path -LiteralPath $list) -or
         !(Select-String -LiteralPath $profile -Pattern $deployedVersion -Encoding UTF8 -Quiet) -or
         !(Select-String -LiteralPath $profile -Pattern 'lua_processor@\*mafu_filter\*segments' -Encoding UTF8 -Quiet) -or
         !(Select-String -LiteralPath $profile -Pattern 'lua_processor@\*mafu_filter\*literal_key' -Encoding UTF8 -Quiet) -or
         !(Select-String -LiteralPath $profile -Pattern 'lua_translator@\*mafu_filter\*literal' -Encoding UTF8 -Quiet) -or
         !(Select-String -LiteralPath $profile -Pattern 'lua_filter@\*mafu_filter' -Encoding UTF8 -Quiet) -or
         !(Select-String -LiteralPath $list -Pattern 'schema:\s*"?mafu\b' -Encoding UTF8 -Quiet)) {
        throw "未确认部署完成。请检查 $userDir 中的 default.custom.yaml 以及小狼毫部署结果。"
    }
    if (!(Get-Process -Name WeaselServer -ErrorAction SilentlyContinue)) {
        Start-Process -FilePath (Join-Path $install 'WeaselServer.exe') -WindowStyle Hidden -WorkingDirectory $install
    }
    Write-MafuStage 74 '正在注册系统输入法和开始菜单入口'
    $component = Join-Path $PSScriptRoot 'installer\Register-Mafu.ps1'
    & $component -OwnWeasel:$fresh -NoStartup:$NoStartup
    if ($LASTEXITCODE) { throw 'Windows 注册步骤未完成，请检查授权后重试。' }
} catch {
    # Roll back only the files we wrote, never edits made during deployment.
    $cause = $_
    foreach ($change in $changes) {
        Assert-MafuLocation $change.path
        if (!(Test-Path -LiteralPath $change.path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $change.path).Hash -ne $change.hash) { continue }
        if (Test-Path -LiteralPath $change.backup -PathType Leaf) {
            Assert-MafuLocation $change.backup
            [IO.File]::Replace($change.backup, $change.path, [NullString]::Value)
        } else {
            Remove-Item -LiteralPath $change.path
        }
    }
    if ($deployed) { try { Invoke-MafuDeploy $install } catch { Write-Warning $_.Exception.Message } }
    if ($previousApp -and !(Test-MafuAdministrator) -and (Test-Path -LiteralPath $MafuCandidates)) {
        Start-Process -FilePath $MafuCandidates -WorkingDirectory $MafuRoot -WindowStyle Normal
    }
    throw $cause
}
foreach ($change in $changes) {
    if (Test-Path -LiteralPath $change.backup -PathType Leaf) { Remove-Item -LiteralPath $change.backup }
}
Write-MafuStage 92 '正在初始化独立用户词库并保留已有设置'
if ($EmptyProfile -and !$previousApp) { Invoke-MafuProfile '--init-profile empty' }
else { Invoke-MafuProfile '--init-profile recommended' }
if (!(Test-MafuAdministrator)) {
    # Launch here, after the elevated registration helper returns. The panel
    # needs only the original interactive user's rights.
    # MatouCandidates is a windowless tray app until the user requests a form.
    # SW_HIDE can hide that first interactive window, including the tutorial.
    $panel = Start-Process -FilePath $MafuCandidates -WorkingDirectory $MafuRoot -WindowStyle Normal -PassThru
    if ($panel.WaitForExit(1000) -and $panel.ExitCode -ne 0) {
        throw '游戏候选窗启动失败。请从开始菜单打开「马头输入法游戏候选窗」。'
    }
} else {
    Write-Output '安装程序当前有管理员权限。请在开始菜单打开「马头输入法游戏候选窗」，让它以普通权限运行。'
}
Write-MafuStage 100 '安装完成'
Write-Output 'MAFU_DONE'
