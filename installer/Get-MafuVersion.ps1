param([switch]$Binary)

# Use the same release number for Rime, Windows registration and packaging.
$schema = Join-Path $PSScriptRoot '..\rime\mafu.schema.yaml'
if (!(Test-Path -LiteralPath $schema)) {
    $schema = Join-Path $PSScriptRoot '..\src\rime\mafu.schema.yaml'
}
$entry = @(Select-String -LiteralPath $schema -Encoding UTF8 -Pattern '^  version: "([0-9]+\.[0-9]+(?:\.[0-9]+)?)"\s*$' -ErrorAction Stop)
if ($entry.Count -ne 1) { throw 'Expected a single version in mafu.schema.yaml.' }
$release = $entry[0].Matches[0].Groups[1].Value
if (!$Binary) { return $release }

# A Windows file version always has four parts.
$number = [version]$release
return [version]::new($number.Major, $number.Minor, [Math]::Max(0, $number.Build), 0).ToString()
