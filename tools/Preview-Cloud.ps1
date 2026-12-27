#requires -Version 7.4
# Windows only. Run the entry square with an isolated API, database and settings window.
# -RoundTrip verifies publishing, searching and importing without opening the preview.
param([switch] $RoundTrip)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '请在 Windows 上体验词条广场。' }
$context, $hostPipe = $env:DOCKER_CONTEXT, $env:DOCKER_HOST
$started = $false
try {
    # The test publishes only to the local Docker Desktop engine.
    $env:DOCKER_CONTEXT = $null
    $env:DOCKER_HOST = 'npipe:////./pipe/docker_engine'
    $desktop = Get-Process -Name 'Docker Desktop','com.docker.backend' -ErrorAction SilentlyContinue
    $engine = docker info --format '{{.OSType}}' 2>$null
    if ($LASTEXITCODE) {
        Write-Host '正在启动 Docker Desktop。不会改变开机启动设置。'
        docker desktop start --timeout 180
        if ($LASTEXITCODE) { throw '请检查 Docker Desktop 和 WSL 是否可用。' }
        $started = !$desktop
        $engine = docker info --format '{{.OSType}}'
    }
    if ($engine -ne 'linux') { throw '请使用 Docker Desktop 的 Linux 容器模式。' }
    $test = Join-Path $PSScriptRoot '../tests/cloud/Test-Cloud.ps1'
    Write-Host '正在准备本机词条广场。示例词条仅在本机可见，不会读取已安装输入法的个人词库。'
    if ($RoundTrip) { & $test -RoundTrip }
    else { & $test -Preview }
} finally {
    if ($started) {
        $running = docker ps -q
        if (!$LASTEXITCODE -and !$running) {
            Write-Host '体验结束，正在关闭此次启动的 Docker Desktop。'
            docker desktop stop --timeout 90
            if ($LASTEXITCODE) { Write-Warning 'Docker Desktop 未正常停止，请检查。' }
        } else {
            Write-Warning '检测到其他容器或无法确认状态，已保留 Docker Desktop。'
        }
    }
    $env:DOCKER_HOST = $hostPipe
    $env:DOCKER_CONTEXT = $context
}
