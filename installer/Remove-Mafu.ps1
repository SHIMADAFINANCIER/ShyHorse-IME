[CmdletBinding()]
param([switch]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
function Show-MafuNotice([string]$text, [string]$icon='Information') {
    [void][Windows.Forms.MessageBox]::Show($text,'马头输入法','OK',$icon)
}
try {
    . (Join-Path $PSScriptRoot 'Common.ps1')
    if (![Environment]::Is64BitProcess -or (!$Preview -and !(Test-MafuAdministrator)) -or $PSScriptRoot -ne $MafuRoot) {
        throw '请从 Windows 设置或开始菜单使用卸载按钮。'
    }
    Assert-MafuLocation $MafuRoot
    Assert-MafuLocation $MafuState
    foreach ($file in $MafuPayload) { Assert-MafuLocation (Join-Path $MafuRoot $file) }
    $state = Get-Content -LiteralPath $MafuState -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($state.owner -ne $MafuSid) { throw '请在安装马头输入法的账户下卸载。' }
    $dedicated = $false
    try { $dedicated = Test-MafuDedicatedHost $state } catch { $dedicated = $false }
    $prompt = if ($dedicated) { 'ask' } else { 'ask-shared' }
    if ($Preview) { Write-Output $prompt; & $MafuAdmin inspect; exit 0 }
    & $MafuAdmin $prompt
    $answer = $LASTEXITCODE
    if ($answer -eq 0) { exit 0 }
    if ($answer -notin @(1,2)) { throw '未确认卸载操作。' }
    $removeHost = ($answer -eq 2 -and $dedicated)
    if ($removeHost) {
        & $MafuAdmin inspect
        if ($LASTEXITCODE -ne 0 -or !(Test-MafuDedicatedHost $state)) { throw '小狼毫配置已变化。请重新打开卸载程序。' }
    }

    # A cancelled preview or confirmation must leave the running panel alone.
    Stop-MafuCandidates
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
    if ($removeHost) { Show-MafuNotice '已卸载马头输入法和小狼毫。已打开的应用可能需要重新打开才能刷新键盘列表。' }
    else { Show-MafuNotice '已卸载马头输入法。小狼毫及其他自定义数据已保留。' }
} catch {
    if ($Preview) { throw }
    Show-MafuNotice ('卸载未完成。' + [Environment]::NewLine + $_.Exception.Message) 'Error'
    exit 1
}
