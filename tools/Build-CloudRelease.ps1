# Run on the Windows build machine after deploying the domain. No uploads.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Domain,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$Domain = $Domain.Trim().ToLowerInvariant()
if ($Domain.Length -gt 253 -or
    $Domain -cnotmatch '\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}\z' -or
    $Domain -match '(^|\.)example\.(com|net|org)$|\.(invalid|local|localhost|test|example)$') {
    throw '请填写已部署的实际域名，不含协议、路径和端口。'
}
$origin = "https://$Domain"
Add-Type -AssemblyName System.Net.Http
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$handler.UseCookies = $false
$handler.SslProtocols = [Security.Authentication.SslProtocols]::Tls12
$client = [Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(20)
$client.MaxResponseContentBufferSize = 2MB
function Read-MatouCloudResponse([string]$Endpoint, [int]$ExpectedStatus) {
    $response = $client.GetAsync("$origin$Endpoint").GetAwaiter().GetResult()
    try {
        if ([int]$response.StatusCode -ne $ExpectedStatus) {
            throw "请检查 $Endpoint 的访问控制和服务状态。期望 HTTP $ExpectedStatus，实际为 $([int]$response.StatusCode)。"
        }
        if ($ExpectedStatus -eq 200) {
            if ($response.Content.Headers.ContentType.MediaType -ne 'application/json') { throw "返回类型异常 $Endpoint" }
            return ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json)
        }
    } finally { $response.Dispose() }
}
try {
    $health = Read-MatouCloudResponse '/healthz' 200
    if ($health.status -cne 'ok') { throw '数据库就绪检查失败。' }
    $list = Read-MatouCloudResponse '/api/v1/entries?page=1&sort=hot' 200
    if ($list.page -ne 1 -or $list.items -isnot [array] -or $list.items.Count -gt 10 -or $list.hasMore -isnot [bool]) {
        throw '词条广场列表格式异常，已停止打包。'
    }
    foreach ($row in $list.items) {
        if ($row.id -cnotmatch '^[a-f0-9]{24}$' -or [string]::IsNullOrWhiteSpace($row.word) -or
            $null -eq $row.imports -or $row.imports -lt 0 -or $row.items -isnot [array] -or $row.items.Count -gt 1) {
            throw '词条广场版本或数据格式异常，已停止打包。'
        }
    }
    Read-MatouCloudResponse '/admin/entries' 404
} finally { $client.Dispose() }
Write-Host "已核对 $origin 的 HTTPS、数据库、词条广场和管理接口隔离。"
if ($CheckOnly) { return }
& (Join-Path $PSScriptRoot 'Package.ps1') -CloudBaseUrl $origin
& (Join-Path $PSScriptRoot 'Test-Release.ps1')
