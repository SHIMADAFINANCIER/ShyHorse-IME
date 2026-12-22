# Shared state for the desktop registration and the matching uninstaller.
$MafuRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'MatouInput'
$MafuAdmin = Join-Path $MafuRoot 'MafuControl.exe'
$MafuState = Join-Path $MafuRoot 'installation.json'
$MafuUninstall = Join-Path $MafuRoot 'Uninstall.exe'
$MafuArp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MatouInput'
$MafuPrograms = [Environment]::GetFolderPath('Programs')
$MafuShortcut = Join-Path $MafuPrograms '卸载马头输入法.lnk'
$MafuCandidates = Join-Path $MafuRoot 'MatouCandidates.exe'
$MafuStartup = [Environment]::GetFolderPath('Startup', [Environment+SpecialFolderOption]::DoNotVerify)
$MafuCandidateLinks = @(
    (Join-Path $MafuPrograms '马头输入法游戏候选窗.lnk')
    (Join-Path $MafuStartup '马头输入法游戏候选窗.lnk')
)
$MafuSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$MafuBaseId = '0804:{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}{3D02CAB6-2B8E-4781-BA20-1C9267529467}'
$MafuId = '0804:{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}{EBBDEC02-3DE0-4695-971B-80D9BB6C871E}'
$MafuPayload = @('Uninstall.exe','Mafu.ico','Common.ps1','Remove-Mafu.ps1','MafuControl.exe','MafuControl32.exe','MatouCandidates.exe')
$WeaselHome = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Rime\weasel-0.18.0'
$WeaselRemove = Join-Path $WeaselHome 'uninstall.exe'

function Test-MafuAdministrator {
    $p = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-MafuLocation([string]$path) {
    if (Test-Path -LiteralPath $path) {
        $entry = Get-Item -LiteralPath $path -Force
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "不处理链接路径 $path" }
    }
}
function Stop-MafuCandidates {
    if (!(Test-Path -LiteralPath $MafuCandidates -PathType Leaf)) { return }
    Assert-MafuLocation $MafuRoot
    Assert-MafuLocation $MafuCandidates
    $stop = Start-Process -FilePath $MafuCandidates -WorkingDirectory $MafuRoot -ArgumentList '--stop' -WindowStyle Hidden -PassThru
    if (!$stop.WaitForExit(12000) -or $stop.ExitCode -ne 0) {
        throw '游戏候选窗未退出，请在托盘菜单中退出候选窗后重试。'
    }
}
function Invoke-MafuManager([string]$action) {
    foreach ($component in 'MafuControl.exe','MafuControl32.exe') {
        & (Join-Path $MafuRoot $component) $action
        if ($LASTEXITCODE -ne 0) { throw "输入法操作未完成，步骤 $action ($component)。" }
    }
}
function Get-MafuTips {
    $languages = Get-WinUserLanguageList
    $item = $languages | Where-Object { $_.LanguageTag -in @('zh-Hans-CN','zh-CN','zh-Hans') } | Select-Object -First 1
    if (!$item) { throw '没有找到简体中文的 Windows 语言配置。' }
    return $item.InputMethodTips
}
function Set-MafuTip([bool]$installing, [bool]$useBase) {
    $all = Get-WinUserLanguageList
    $zh = $all | Where-Object { $_.LanguageTag -in @('zh-Hans-CN','zh-CN','zh-Hans') } | Select-Object -First 1
    if (!$zh) { throw '找不到简体中文输入法列表。' }
    $old = @($zh.InputMethodTips)
    $next = [Collections.Generic.List[string]]::new()
    foreach ($tip in $old) {
        if ($tip -eq $MafuId) {
            if ($installing) { $next.Add($MafuId) }
            elseif ($useBase -and $old -notcontains $MafuBaseId) { $next.Add($MafuBaseId) }
        } elseif ($tip -eq $MafuBaseId -and $useBase -and $installing) {
            if ($old -notcontains $MafuId) { $next.Add($MafuId) }
        } else { $next.Add($tip) }
    }
    if ($installing -and !$next.Contains($MafuId)) { $next.Add($MafuId) }
    if (($next -join '|') -ne ($old -join '|')) {
        $zh.InputMethodTips.Clear()
        foreach ($tip in $next) { [void]$zh.InputMethodTips.Add($tip) }
        Set-WinUserLanguageList -LanguageList $all -Force -WarningAction SilentlyContinue
    }
    $actual = @(Get-MafuTips)
    if (($actual -contains $MafuId) -ne $installing) { throw 'Windows 未更新马头输入法的启用状态。' }
    foreach ($tip in $old) {
        if ($tip -notin @($MafuId,$MafuBaseId) -and $actual -notcontains $tip) {
            throw '其他输入法发生了变化，请检查系统键盘设置。'
        }
    }
}
function Test-MafuDedicatedHost($state) {
    if (!$state.hostOwned -or $state.owner -ne $MafuSid) { return $false }
    $hostKey = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' -ErrorAction SilentlyContinue
    if (!$hostKey -or $hostKey.WeaselRoot -ne $WeaselHome) { return $false }
    Assert-MafuLocation (Split-Path -Parent $WeaselHome)
    Assert-MafuLocation $WeaselHome
    Assert-MafuLocation $WeaselRemove
    if (!(Test-Path -LiteralPath $WeaselRemove -PathType Leaf) -or
        (Get-FileHash -LiteralPath $WeaselRemove).Hash -ne $state.hostUninstaller) { return $false }
    # Only remove an unchanged, dedicated host. Do not take other users'
    # input method out of service on a shared computer.
    $users = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    foreach ($key in Get-ChildItem -LiteralPath $users) {
        if ($key.PSChildName -eq $MafuSid -or $key.PSChildName -notmatch '^S-1-(5-21|12-1)-') { continue }
        $other = $key.GetValue('ProfileImagePath')
        if ($other -and (Test-Path -LiteralPath (Join-Path $other 'AppData\Roaming\Rime'))) { return $false }
    }
    $snapshot = @(Get-MafuHostSnapshot)
    return ($snapshot.Count -gt 0 -and ($snapshot -join '|') -ceq ($state.hostFiles -join '|'))
}
function Get-MafuHostSnapshot {
    foreach ($subdir in '','data','data\opencc') {
        $folder = if ($subdir) { Join-Path $WeaselHome $subdir } else { $WeaselHome }
        Assert-MafuLocation $folder
        if (!(Test-Path -LiteralPath $folder)) { throw "缺少小狼毫目录 $folder" }
        foreach ($entry in Get-ChildItem -Force -LiteralPath $folder | Sort-Object Name) {
            if ($entry.PSIsContainer -and $entry.FullName -in @((Join-Path $WeaselHome 'data'),(Join-Path $WeaselHome 'data\opencc'))) { continue }
            if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '小狼毫的安装目录包含额外数据。' }
            $subdir + '/' + $entry.Name + '=' + (Get-FileHash -LiteralPath $entry.FullName).Hash
        }
    }
}
