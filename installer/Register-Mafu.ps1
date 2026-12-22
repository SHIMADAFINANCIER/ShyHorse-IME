[CmdletBinding()]
param([switch]$OwnWeasel, [switch]$VerifyOnly, [guid]$Report = [Guid]::Empty)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')
trap {
    if ($Report -ne [Guid]::Empty) {
        $errorLog = Join-Path ([IO.Path]::GetTempPath()) ("Matou-" + $Report + ".txt")
        $file = [IO.File]::Open($errorLog,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
        try {
            $data = [Text.Encoding]::UTF8.GetBytes($_.Exception.Message + [Environment]::NewLine + $_.ScriptStackTrace)
            $file.Write($data,0,$data.Length)
        } finally { $file.Dispose() }
    }
    break
}
if (![Environment]::Is64BitProcess) { throw '请在 64 位 Windows PowerShell 中运行。' }
$mafuVersion = & (Join-Path $PSScriptRoot 'Get-MafuVersion.ps1')
if (!(Test-MafuAdministrator) -and !$VerifyOnly) {
    $ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $token = [Guid]::NewGuid()
    $argsForChild = @('-NoProfile','-ExecutionPolicy','RemoteSigned','-File',('"' + $PSCommandPath + '"'),'-Report',$token.ToString())
    if ($OwnWeasel) { $argsForChild += '-OwnWeasel' }
    $child = Start-Process -FilePath $ps -ArgumentList $argsForChild -WindowStyle Hidden -Verb RunAs -Wait -PassThru
    if ($child.ExitCode) {
        $errorLog = Join-Path ([IO.Path]::GetTempPath()) ("Matou-" + $token + ".txt")
        if (Test-Path -LiteralPath $errorLog) {
            $details = Get-Content -LiteralPath $errorLog -Raw -Encoding UTF8
            Remove-Item -LiteralPath $errorLog
            throw $details
        }
        throw '注册系统入口未完成。请用当前用户的管理员权限重试。'
    }
    & $PSCommandPath -VerifyOnly
    return
}

Assert-MafuLocation $MafuRoot
$record = $null
$shell = New-Object -ComObject WScript.Shell
if (Test-Path -LiteralPath $MafuState) {
    Assert-MafuLocation $MafuState
    $record = Get-Content -LiteralPath $MafuState -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($record.owner -ne $MafuSid) { throw '安装记录属于其他 Windows 账户。' }
}
if (!$VerifyOnly) {
    $userDir = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Rime'
    if (!(Test-Path -LiteralPath (Join-Path $userDir 'mafu-installed.json')) -or
        !(Test-Path -LiteralPath (Join-Path $userDir 'build\mafu.schema.yaml'))) {
        throw '未找到当前账户的马头输入法，请先运行安装脚本部署方案。'
    }
    $existing = @(Get-MafuTips)
    if (!$existing.Count) { throw '找不到已启用的中文键盘。' }
    $own = if ($record) { $record.hostOwned } else { $OwnWeasel.IsPresent }
    $replace = if ($record) { $record.replaceBase } else { $own -and ($existing -contains $MafuBaseId) }
    $previousArp = Get-ItemProperty -LiteralPath $MafuArp -ErrorAction SilentlyContinue
    if ($previousArp -and $previousArp.InstallLocation -ne $MafuRoot) { throw '已有其他程序使用了相同的卸载注册项。' }
    foreach ($path in $MafuCandidateLinks) {
        Assert-MafuLocation $path
        if ((Test-Path -LiteralPath $path) -and (!$record -or $shell.CreateShortcut($path).TargetPath -ne $MafuCandidates)) {
            throw "检测到其他同名的快捷方式，已保留它。请检查 $path"
        }
    }
    if (!$record) {
        if ((Test-Path -LiteralPath $MafuRoot) -and @(Get-ChildItem -LiteralPath $MafuRoot -Force).Count) {
            throw '程序目录包含未知文件，已保留原有文件。'
        }
        if ((Test-Path -LiteralPath $MafuArp) -or (Test-Path -LiteralPath $MafuShortcut)) {
            throw '检测到其他同名的卸载入口。'
        }
        $record = [ordered]@{
            version=$mafuVersion;owner=$MafuSid;replaceBase=$replace;hostOwned=$false
            hostUninstaller='';hostFiles=@()
        }
        if ($own -and (Test-Path -LiteralPath $WeaselRemove)) {
            $record.hostUninstaller = (Get-FileHash -LiteralPath $WeaselRemove).Hash
            $record.hostFiles = @(Get-MafuHostSnapshot)
            $record.hostOwned = $true
        }
    }
    foreach ($file in $MafuPayload) {
        $src = if ($file -eq 'Uninstall.exe') { Join-Path (Split-Path -Parent $PSScriptRoot) $file } else { Join-Path $PSScriptRoot $file }
        if (!(Test-Path -LiteralPath $src -PathType Leaf)) { throw "缺少文件 $file" }
        Assert-MafuLocation (Join-Path $MafuRoot $file)
    }
    # The outer installer also stops the old panel before updating its Lua
    # module. Check again here in case the user restarted it during deployment.
    Stop-MafuCandidates
    $record.version = $mafuVersion
    New-Item -Path $MafuRoot -ItemType Directory -Force | Out-Null
    foreach ($file in $MafuPayload) {
        $src = if ($file -eq 'Uninstall.exe') { Join-Path (Split-Path -Parent $PSScriptRoot) $file } else { Join-Path $PSScriptRoot $file }
        Copy-Item -LiteralPath $src -Destination (Join-Path $MafuRoot $file) -Force
    }
    [IO.File]::WriteAllText($MafuState, ($record | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    $uninstaller = '"' + $MafuUninstall + '"'
    if (!$previousArp) { New-Item -Path $MafuArp -Force | Out-Null }
    $properties = [ordered]@{
        DisplayName='马头输入法'; DisplayVersion=$mafuVersion; Publisher='马头输入法'
        DisplayIcon=$MafuUninstall + ',0'; InstallLocation=$MafuRoot
        UninstallString=$uninstaller
    }
    if (!$previousArp.InstallDate) { $properties.InstallDate = Get-Date -Format 'yyyyMMdd' }
    foreach ($property in $properties.Keys) {
        New-ItemProperty -LiteralPath $MafuArp -Name $property -Value $properties[$property] -PropertyType String -Force | Out-Null
    }
    foreach ($attr in 'NoModify','NoRepair') {
        New-ItemProperty -LiteralPath $MafuArp -Name $attr -Value 1 -PropertyType DWord -Force | Out-Null
    }
    $link = $shell.CreateShortcut($MafuShortcut)
    $link.TargetPath = $MafuUninstall
    $link.WorkingDirectory = "$env:SystemRoot\System32"
    $link.IconLocation = "$MafuUninstall,0"
    $link.Description = '移除马头输入法及其专用配置'
    $link.Save()
    # Both shortcuts are per-user. Only an explicit Start menu launch previews
    # candidates. Login starts the tray utility without showing a sample.
    foreach ($path in $MafuCandidateLinks) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        $link = $shell.CreateShortcut($path)
        $link.TargetPath = $MafuCandidates
        $link.WorkingDirectory = $MafuRoot
        $link.IconLocation = "$MafuCandidates,0"
        $link.Arguments = if ($path -eq $MafuCandidateLinks[0]) { '--demo' } else { '' }
        $link.Description = '在英雄联盟对局中显示马头输入法的选词窗口'
        $link.Save()
    }

    Invoke-MafuManager 'register'
    Invoke-MafuManager 'check'
    Set-MafuTip $true $replace
}
if (!$record) { throw '找不到安装记录。' }
Invoke-MafuManager 'check'
$enabled = @(Get-MafuTips)
if (($enabled -notcontains $MafuId) -or ($record.replaceBase -and $enabled -contains $MafuBaseId)) {
    throw '输入法列表与预期不符。'
}
$arp = Get-ItemProperty -LiteralPath $MafuArp
if ($arp.DisplayName -ne '马头输入法' -or $arp.UninstallString -ne ('"'+$MafuUninstall+'"') -or
    !(Test-Path -LiteralPath $MafuUninstall) -or !(Test-Path -LiteralPath $MafuShortcut)) {
    throw '卸载入口验证失败。'
}
if ($record.version -ne $mafuVersion -or $arp.DisplayVersion -ne $mafuVersion -or !(Test-Path -LiteralPath $MafuCandidates -PathType Leaf)) {
    throw '未能确认游戏候选窗版本。'
}
foreach ($path in $MafuCandidateLinks) {
    $link = $shell.CreateShortcut($path)
    $expected = if ($path -eq $MafuCandidateLinks[0]) { '--demo' } else { '' }
    if ($link.TargetPath -ne $MafuCandidates -or [string]$link.Arguments -ne $expected) {
        throw "未能确认游戏候选窗快捷方式 $path"
    }
}
Write-Output ('Windows 键盘列表 ' + ($enabled -join ', '))
Write-Output ('已安装的应用 ' + $arp.DisplayName + ' ' + $arp.DisplayVersion)
Write-Output ('卸载入口 ' + $arp.UninstallString)
Write-Output '游戏候选窗已加入当前账户的开始菜单和登录启动项。'
Write-Output ('专用小狼毫安装 ' + (Test-MafuDedicatedHost $record))
& $MafuAdmin inspect
if ($LASTEXITCODE -notin @(0,3)) { throw '无法核实小狼毫配置。' }
exit 0
