param([string]$Directory = $PSScriptRoot)
# The build and the extracted installer must accept the same upstream binary.
$ErrorActionPreference = 'Stop'
$path = Join-Path $Directory 'weasel-0.18.0.0-installer.exe'
$sha256 = 'F2EEBDC008DF4516A3392FB581885974A1AF4A66AEF8609BBDC9F7910B9943A8'
if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
    throw '缺少内置的小狼毫安装包。请使用完整的马头输入法 Setup.exe 重试。'
}
if (((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $sha256) {
    throw '内置的小狼毫安装包校验失败，已停止安装。请重新获取马头输入法 Setup.exe。'
}
return $path
