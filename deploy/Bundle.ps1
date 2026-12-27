# Run from Windows. Only these source files and (optionally) the three
# Linux/amd64 runtime images go to the server. Never archive a live deploy/.
[CmdletBinding()]
param(
    [switch]$OfflineImages,
    [string]$Destination = (Join-Path $PSScriptRoot '..\dist\cloud')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$files = @(
    '.dockerignore', 'LICENSE', 'docs/cloud.md',
    'server/CloudApi.csproj', 'server/Dockerfile', 'server/DictionaryDocument.cs',
    'server/Program.cs', 'server/ShareStore.cs', 'src/settings/ProfileGlyphs-16.24.8485056.json',
    'deploy/Admin/Admin.csproj', 'deploy/Admin/Program.cs', 'deploy/caddy/Caddyfile',
    'deploy/cloud.sh', 'deploy/compose.yaml', 'deploy/mongo-init.js'
)
foreach ($file in $files) {
    $item = Get-Item -LiteralPath (Join-Path $root $file) -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $file" }
}
if ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'cloud.sh')).Contains("`r")) {
    throw 'Save deploy/cloud.sh with LF line endings before packaging.'
}
$dir = (New-Item -Path $Destination -ItemType Directory -Force).FullName
$name = if ($OfflineImages) { 'shyhorse-cloud-offline.tar.gz' } else { 'shyhorse-cloud.tar.gz' }
$target = Join-Path $dir $name
$stage = (New-Item -Path (Join-Path $dir ([guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
$temp = Join-Path $stage $name
$images = Join-Path $stage 'deploy/images.tar'
try {
    $extra = @()
    if ($OfflineImages) {
        $imagesToSave = @('mongo:8.0.40', 'caddy:2.11.9-alpine')
        foreach ($image in $imagesToSave) {
            $platform = & docker image inspect --format '{{.Os}}/{{.Architecture}}' $image 2>$null
            if ($LASTEXITCODE -or $platform -ne 'linux/amd64') {
                & docker pull --platform linux/amd64 $image
                if ($LASTEXITCODE) { throw "Cannot pull $image" }
            }
        }
        $api = 'shyhorse-cloud-api:2.0'
        & docker build --platform linux/amd64 --file (Join-Path $root 'server/Dockerfile') --tag $api $root
        if ($LASTEXITCODE) { throw 'API image build failed.' }
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $images))
        & docker image save --output $images $api @imagesToSave
        if ($LASTEXITCODE) { throw 'Image export failed.' }
        $extra = @('-C', $stage, 'deploy/images.tar')
    }
    & tar.exe -czf $temp -C $root @files @extra
    if ($LASTEXITCODE) { throw 'Archive creation failed.' }
    $entries = @(& tar.exe -tzf $temp)
    if ($LASTEXITCODE) { throw 'Archive verification failed.' }
    if ($OfflineImages) { $files += 'deploy/images.tar' }
    if (Compare-Object $files $entries -CaseSensitive) { throw 'Unexpected archive contents.' }
    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $temp).Hash.ToLowerInvariant()
    Move-Item -LiteralPath $temp -Destination $target -Force
    [IO.File]::WriteAllText("$target.sha256", "$digest  $name`n", [Text.Encoding]::ASCII)
    Get-Item -LiteralPath $target, "$target.sha256"
} finally {
    foreach ($temporaryFile in $temp, $images) {
        if (Test-Path -LiteralPath $temporaryFile -PathType Leaf) { Remove-Item -LiteralPath $temporaryFile }
    }
    if ($OfflineImages -and (Test-Path -LiteralPath "$stage/deploy")) { [IO.Directory]::Delete("$stage/deploy") }
    [IO.Directory]::Delete($stage)
}
