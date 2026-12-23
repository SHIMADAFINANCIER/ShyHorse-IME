[CmdletBinding()]
param(
    [switch]$InstallWeasel,
    [switch]$Remove,
    [switch]$CheckOnly,
    [switch]$AdoptInstalledHost
)
# -InstallWeasel permits installing the upstream Windows IME if it is missing.
# -AdoptInstalledHost is only for migration of a dedicated 2.0 installation.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'rime'
if (!(Test-Path -LiteralPath $source) -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot '..\tools\Package.ps1'))) {
    throw '当前目录是安装脚本源码。请在仓库根目录运行 .\tools\Package.ps1，解压 dist 下的安装包后再运行安装程序。'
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

function Get-MafuUserPath {
    $location = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Rime\Weasel' -ErrorAction SilentlyContinue).RimeUserDir
    if (!$location) { return (Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Rime') }
    return [Environment]::ExpandEnvironmentVariables($location)
}

function Get-MafuChannel($manifest) {
    if ($manifest.channel -is [string] -and $manifest.channel -cmatch '\A[0-9a-f]{32}\z') {
        return $manifest.channel
    }
    # The pipe name belongs to this Rime profile, not the shared program dir.
    return [Guid]::NewGuid().ToString('N')
}

function Write-MafuProfileFiles([string]$dir, [string]$channel, [string]$filterSource) {
    $hashes = [ordered]@{}
    New-Item -Path (Join-Path $dir 'lua') -ItemType Directory -Force | Out-Null
    foreach ($item in $rel) {
        $dest = Join-Path $dir $item
        if ($item -eq 'lua\mafu_filter.lua') {
            [IO.File]::WriteAllText($dest, $filterSource.Replace('__MATOU_PIPE_KEY__', $channel), $encoding)
        } else {
            Copy-Item -LiteralPath (Join-Path $source $item) -Destination $dest -Force
        }
        # The installed Lua filter differs from the distributable template.
        $hashes[$item] = (Get-FileHash -LiteralPath $dest).Hash
    }
    return $hashes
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
        Write-Output '正在从 Rime 官方 GitHub 下载小狼毫 0.18.0…'
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $setup -TimeoutSec 150
    }
    if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne $sha) {
        throw "安装包与官方发行文件的校验值不同，已停止。请检查 $setup"
    }
    Write-Output '已校验官方安装包。正在安装小狼毫…'
    $proc = Start-Process -FilePath $setup -ArgumentList '/S' -WorkingDirectory "$env:SystemRoot\System32" -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(180000)) { throw '小狼毫安装尚未结束。请等待安装结束后再运行本脚本。' }
    if ($proc.ExitCode -ne 0) { throw "小狼毫安装没有完成，返回值 $($proc.ExitCode)。" }
}

if ($Remove -and $InstallWeasel) { throw '不能同时安装和移除。' }
$install = Get-MafuWeaselRoot
$fresh = !$install -and !(Test-Path -LiteralPath (Get-MafuUserPath))
if (!$Remove) {
    foreach ($item in $rel) {
        if (!(Test-Path -LiteralPath (Join-Path $source $item) -PathType Leaf)) { throw "缺少文件 $item" }
    }
    $mafuVersion = & (Join-Path $PSScriptRoot 'installer\Get-MafuVersion.ps1')
}
if ($CheckOnly) {
    if (!$Remove) { Write-Output ("马头输入法版本  " + $mafuVersion) }
    Write-Output ("小狼毫目录  " + $install)
    Write-Output ("方案目录  " + (Get-MafuUserPath))
    Write-Output ("方案文件  " + $rel.Count)
    return
}
. (Join-Path $PSScriptRoot 'installer\Common.ps1')
if ($Remove -and (Test-Path -LiteralPath $MafuUninstall)) {
    Start-Process -FilePath $MafuUninstall -WindowStyle Hidden
    return
}
if (!$Remove) {
    if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'installer\MatouCandidates.exe') -PathType Leaf)) {
        throw '未找到游戏候选窗程序。请完整解压安装包。'
    }
    $filterSource = [IO.File]::ReadAllText((Join-Path $source 'lua\mafu_filter.lua'), $encoding)
    if (!$filterSource.Contains('__MATOU_PIPE_KEY__')) { throw '输入法候选配置与安装包版本不匹配。' }
}
if (!$install -and $InstallWeasel) {
    Install-MafuHost
    $install = Get-MafuWeaselRoot
}
if (!$install -and !$Remove) {
    throw '未检测到小狼毫。请先安装小狼毫 0.18.0 或运行安装马头输入法.cmd。'
}
$userDir = Get-MafuUserPath
$custom = Join-Path $userDir 'default.custom.yaml'
$hasCustom = Test-Path -LiteralPath $custom
$old = if ($hasCustom) { [IO.File]::ReadAllText($custom, $encoding) } else { '' }
$stamp = Join-Path $userDir 'mafu-installed.json'
$owned = if (Test-Path -LiteralPath $stamp) { Get-Content -LiteralPath $stamp -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
if ($owned -and !$Remove) {
    Write-Output ("检测到马头输入法 {0}，正在原地更新到 {1}，无需先卸载。" -f $owned.version, $mafuVersion)
}
if ($Remove -and !$owned) { Write-Output '此目录没有由本脚本安装的马头输入法。'; return }
$next = $old
if (!$Remove -and !$old.Contains('# mafu-profile') -and $old -notmatch '(?m)schema:\s*[''"]?mafu\b') {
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
if ($Remove) {
    $next = [regex]::Replace($old, '(?m)^[ \t]*' + [regex]::Escape($patchLine.TrimStart()) + '[ \t]*(?:\r?\n|$)', '')
    $next = [regex]::Replace($next, '(?m)^[ \t]*- schema: mafu  # mafu-profile[ \t]*(?:\r?\n|$)', '')
}

# A different file under the same name is never replaced without ownership.
Assert-MafuLocation $userDir
Assert-MafuLocation (Join-Path $userDir 'lua')
Assert-MafuLocation $stamp
foreach ($item in $rel) {
    $dest = Join-Path $userDir $item
    $previous = if ($owned) { $owned.hashes.$item } else { $null }
    Assert-MafuLocation $dest
    if (Test-Path -LiteralPath $dest) {
        $disk = (Get-FileHash -LiteralPath $dest).Hash
        if ($disk -ne $previous) { throw "已有同名文件或文件经过本地修改，已保留它。请先检查 $dest" }
    }
}
if (Test-Path -LiteralPath $MafuState) {
    $previousApp = Get-Content -LiteralPath $MafuState -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($previousApp.owner -ne $MafuSid) { throw '安装记录属于其他 Windows 账户。' }
    Stop-MafuCandidates
}
if (!$Remove) {
    $channel = Get-MafuChannel $owned
    $hashes = Write-MafuProfileFiles $userDir $channel $filterSource
    $created = if ($owned) { $owned.created } else { !$hasCustom }
    $wasEmpty = if ($owned) { $owned.wasEmpty } else { $old.Length -eq 0 }
    $record = [ordered]@{version=$mafuVersion; created=$created; wasEmpty=$wasEmpty; hashes=$hashes; channel=$channel}
    [IO.File]::WriteAllText($stamp,($record | ConvertTo-Json -Depth 4),$encoding)
}
if ($next -cne $old) {
    if ($hasCustom -and !$Remove) {
        $backupPath = Join-Path $userDir ('default.custom.yaml.before-mafu-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
        Copy-Item -LiteralPath $custom -Destination $backupPath
    }
    if ($Remove -and $owned.wasEmpty -and ($old -ceq $defaultPatch -or $old -ceq $freshPatch)) {
        if ($owned.created) { Remove-Item -LiteralPath $custom }
        else { [IO.File]::WriteAllText($custom, '', $encoding) }
    } else { [IO.File]::WriteAllText($custom,$next,$encoding) }
}
if ($Remove) {
    foreach ($item in $rel) {
        $dest = Join-Path $userDir $item
        if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest }
    }
    Remove-Item -LiteralPath $stamp
}
if ($install) {
    Write-Output '正在部署小狼毫。期间可能短暂提示「算法服务维护中」，请等待完成。'
    Invoke-MafuDeploy $install
}
if ($Remove) { Write-Output '已移除马头输入法，保留小狼毫和其他输入方案。'; return }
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
$component = Join-Path $PSScriptRoot 'installer\Register-Mafu.ps1'
$procArgs = @('-NoProfile','-ExecutionPolicy','RemoteSigned','-File',$component)
if ($fresh -or ($AdoptInstalledHost -and $owned -and $owned.wasEmpty)) { $procArgs += '-OwnWeasel' }
& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @procArgs
if ($LASTEXITCODE) {throw '已部署小狼毫方案，但 Windows 注册步骤未完成。'}
if (!(Test-MafuAdministrator)) {
    # Launch here, after the elevated registration helper returns. The panel
    # needs only the original interactive user's rights.
    $panel = Start-Process -FilePath $MafuCandidates -WorkingDirectory $MafuRoot -WindowStyle Hidden -PassThru
    if ($panel.WaitForExit(1000) -and $panel.ExitCode -ne 0) {
        throw '游戏候选窗启动失败。请从开始菜单打开「马头输入法游戏候选窗」。'
    }
} else {
    Write-Output '安装程序当前有管理员权限。请在开始菜单打开「马头输入法游戏候选窗」，让它以普通权限运行。'
}
Write-Output ("马头输入法 {0} 已部署。按 Win + 空格选择「马头输入法」。" -f $mafuVersion)
Write-Output '在记事本试打 xialumeishan。1、2 正常输入，3～6 混排整句与分段替写。请看候选标签选词，逐词选完后按 Enter 提交整句，或按 Tab 分段上屏。'
Write-Output '分段时，每次手动发送后重新打开聊天框，按空格取下一段。详见「分段输入说明.txt」。'
