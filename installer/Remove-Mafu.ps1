[CmdletBinding()]
param(
    [switch]$Launch,
    [switch]$Preview,
    [switch]$Apply,
    [switch]$RemoveUserData,
    [switch]$RemoveWeasel,
    [guid]$Report = [Guid]::Empty,
    [string]$OwnerSid
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot 'Common.ps1')
try {
    if (![Environment]::Is64BitProcess -or $PSScriptRoot -ne $MafuRoot) {
        throw '请从 Windows 设置或开始菜单使用卸载按钮。'
    }
    if ($OwnerSid -and $OwnerSid -ne $MafuSid) { throw '授权账户与安装账户不同，已停止操作。' }
    Assert-MafuLocation $MafuRoot
    Assert-MafuLocation $MafuState
    foreach ($file in $MafuPayload) { Assert-MafuLocation (Join-Path $MafuRoot $file) }
    if ($Launch) {
        # Keep the installed executable unlocked for removal. This ordinary
        # process owns only its unique temporary file, even after cancellation.
        $copy = Join-Path ([IO.Path]::GetTempPath()) ('Matou-Uninstall-' + [guid]::NewGuid().ToString('N') + '.exe')
        [IO.File]::Copy($MafuUninstall, $copy, $false)
        try {
            $wizard = Start-Process -FilePath $copy -WorkingDirectory "$env:SystemRoot\System32" -PassThru
            try { $wizard.WaitForExit(); $status = $wizard.ExitCode } finally { $wizard.Dispose() }
        } finally {
            Assert-MafuLocation $copy
            if (Test-Path -LiteralPath $copy -PathType Leaf) { Remove-Item -LiteralPath $copy }
        }
        exit $status
    }
    $state = Get-Content -LiteralPath $MafuState -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($state.owner -ne $MafuSid) { throw '请在安装马头输入法的账户下卸载。' }
    Assert-MafuUserPath $state
    if ($Preview -or $RemoveWeasel) {
        $dedicated = $false
        try {
            if (Test-MafuDedicatedHost $state) {
                & $MafuAdmin inspect
                $dedicated = $LASTEXITCODE -eq 0
            }
        } catch { $dedicated = $false }
        if ($Preview) {
            if ($dedicated) { Write-Output 'MAFU_DEDICATED' }
            Write-Output 'MAFU_DONE'
            exit 0
        }
        if (!$dedicated) { throw '当前小狼毫并非专用安装，或用户资料已变化。请取消勾选移除小狼毫。' }
    }
    if (!$Apply) { throw '请在卸载向导中确认移除选项。' }
    if (!(Test-MafuAdministrator)) {
        Write-Output 'MAFU_STAGE 15 正在请求系统授权'
        $options = @('-Apply')
        if ($RemoveUserData) { $options += '-RemoveUserData' }
        if ($RemoveWeasel) { $options += '-RemoveWeasel' }
        Write-Output 'MAFU_STAGE 35 正在移除输入方案和系统入口'
        Invoke-MafuAdminScript $PSCommandPath $options
        if (Test-Path -LiteralPath $MafuState) { throw '部分程序文件尚未移除，请稍后重试。' }
        Write-Output 'MAFU_STAGE 100 卸载完成'
        Write-Output 'MAFU_DONE'
        exit 0
    }
    # Recheck the actual elevated account and host before changing anything.
    $removeHost = $RemoveWeasel.IsPresent
    Write-Output 'MAFU_STAGE 25 正在关闭候选窗和设置'
    Stop-MafuCandidates
    Wait-MafuPayload
    if ($removeHost) {
        & $MafuAdmin inspect
        if ($LASTEXITCODE -ne 0 -or !(Test-MafuDedicatedHost $state)) { throw '小狼毫配置已变化。请重新打开卸载程序。' }
    }
    Write-Output 'MAFU_STAGE 45 正在移除输入方案和系统入口'
    $reg = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' -ErrorAction SilentlyContinue
    $hasHost = $reg -and $reg.WeaselRoot -and (Test-Path -LiteralPath (Join-Path $reg.WeaselRoot 'WeaselServer.exe'))
    $restore = $hasHost -and $state.replaceBase -and !$removeHost
    Set-MafuTip $false $restore
    Invoke-MafuManager 'unregister'
    if ($removeHost) {
        # Delegate service, architecture-specific TIPs, setup keys and startup
        # removal to the exact upstream NSIS uninstaller recorded at install.
        $un = Start-Process -FilePath $WeaselRemove -WorkingDirectory "$env:SystemRoot\System32" -ArgumentList '/S' -PassThru -WindowStyle Hidden
        if (!$un.WaitForExit(90000) -or $un.ExitCode -ne 0) { throw '小狼毫卸载尚未完成，请稍后重试。' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 350
            $pending = (Test-Path -LiteralPath $WeaselRemove) -or (Test-Path -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Weasel')
        } while ($pending -and $timer.Elapsed.TotalSeconds -lt 55)
        if ($pending) { throw '小狼毫未完全退出。请重启后再试。' }
        & $MafuAdmin clean-host
        if ($LASTEXITCODE) { throw '专用输入方案清理未完成。' }
        $emptyParent = Split-Path -Parent $WeaselHome
        if ((Test-Path -LiteralPath $emptyParent) -and !(Get-ChildItem -LiteralPath $emptyParent -Force)) {
            [IO.Directory]::Delete($emptyParent, $false)
        }
    } else {
        # Release any mapped prism before removing the dedicated cache.
        if ($hasHost) {
            $stop = Start-Process -FilePath (Join-Path $reg.WeaselRoot 'WeaselServer.exe') -WorkingDirectory $reg.WeaselRoot -WindowStyle Hidden -ArgumentList '/quit' -PassThru
            if (!$stop.WaitForExit(15000)) { throw '请稍后再卸载，小狼毫正在退出。' }
        }
        try {
            & $MafuAdmin clean
            if ($LASTEXITCODE) { throw '输入方案清理未完成。' }
            if ($hasHost) {
                $deploy = Start-Process -FilePath (Join-Path $reg.WeaselRoot 'WeaselDeployer.exe') -WorkingDirectory $reg.WeaselRoot -WindowStyle Hidden -ArgumentList '/deploy' -PassThru
                if (!$deploy.WaitForExit(90000) -or $deploy.ExitCode) { throw '小狼毫重新部署未完成。' }
            }
        } finally {
            if ($hasHost -and !(Get-Process WeaselServer -ErrorAction SilentlyContinue)) {
                Start-Process -FilePath (Join-Path $reg.WeaselRoot 'WeaselServer.exe') -WorkingDirectory $reg.WeaselRoot -WindowStyle Hidden
            }
        }
    }

    if ($RemoveUserData) {
        Write-Output 'MAFU_STAGE 80 正在清理马头输入法词库和偏好设置'
        Invoke-MafuProfile '--remove-profile'
        if ($removeHost) {
            $dir = Get-MafuUserPath
            Assert-MafuLocation $dir
            if ((Test-Path -LiteralPath $dir -PathType Container) -and !(Get-ChildItem -LiteralPath $dir -Force)) {
                [IO.Directory]::Delete($dir, $false)
            }
        }
    }
    Write-Output 'MAFU_STAGE 90 正在移除快捷方式和程序文件'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($path in @($MafuShortcut) + $MafuCandidateLinks) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        $link = $shell.CreateShortcut($path)
        $expected = if ($path -eq $MafuShortcut) { $MafuUninstall } else { $MafuCandidates }
        if ($link.TargetPath -eq $expected) { Remove-Item -LiteralPath $path }
    }
    $entry = Get-ItemProperty -LiteralPath $MafuArp -ErrorAction SilentlyContinue
    if ($entry -and $entry.InstallLocation -eq $MafuRoot -and $entry.UninstallString -eq ('"'+$MafuUninstall+'"')) {
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey('Software\Microsoft\Windows\CurrentVersion\Uninstall\MatouInput', $false)
    }
    foreach ($name in $MafuPayload + @('installation.json')) {
        $path = Join-Path $MafuRoot $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
    }
    if (!(Get-ChildItem -LiteralPath $MafuRoot -Force)) { [IO.Directory]::Delete($MafuRoot, $false) }
    Write-Output 'MAFU_STAGE 100 卸载完成'
    Write-Output 'MAFU_DONE'
    exit 0
} catch {
    Write-MafuFailure $_.Exception.Message $Report
    exit 1
}
