# Build the two resources for ProfileStore. No game/font files are shipped.
param([string]$Destination = (Join-Path $PSScriptRoot '..\.build\profile'), [switch]$ReadOnly)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$lexicon = Join-Path $root 'lexicon'
$utf8 = [Text.UTF8Encoding]::new($false)

# CN HUD_Chat, patch 16.24.8485056, FZLTXIHK.TTF. Inclusive Unicode cmap ranges.
$ranges = [IO.File]::ReadAllText((Join-Path $root 'src\settings\ProfileGlyphs-16.24.8485056.json'))
$allowed = [bool[]]::new(65536)
$last = -1
foreach ($pair in ($ranges | ConvertFrom-Json)) {
    if ($pair.Count -ne 2 -or $pair[0] -le $last -or $pair[0] -gt $pair[1] -or $pair[1] -ge $allowed.Length) {
        throw 'Invalid HUD glyph ranges'
    }
    $last = $pair[1]
    for ($cp = $pair[0]; $cp -le $last; $cp++) { $allowed[$cp] = $true }
}
function Test-MatouGlyphs([string]$Text) {
    foreach ($c in $Text.ToCharArray()) { if (!$allowed[[int]$c]) { return $false } }
    return $true
}

# Source, full pinyin, result, and optional comma-separated cut positions.
# Cuts are character counts in the result, matching the editor's BMP offsets.
$records = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
foreach ($line in Get-Content -Encoding UTF8 -LiteralPath (Join-Path $lexicon 'recommended.tsv')) {
    if (!$line.Trim()) { continue }
    if ($line -cnotmatch '^([^\t]{1,48})\t([a-z]{1,64})\t([^\t]{1,48})(?:\t([1-9][0-9]?(?:,[1-9][0-9]?)*))?$') {
        throw "Invalid recommendation: $line"
    }
    $word, $py, $text = $Matches[1], $Matches[2], $Matches[3]
    [int[]]$cuts = @()
    if ($Matches[4]) {
        $cuts = $Matches[4].Split(',')
        $start = 0
        foreach ($end in ($cuts + $text.Length)) {
            if ($end -le $start -or $end -gt $text.Length -or
                [string]::IsNullOrWhiteSpace($text.Substring($start, $end - $start))) {
                throw "Invalid segment in recommendation: $line"
            }
            $start = $end
        }
    }
    if (!(Test-MatouGlyphs $word) -or !(Test-MatouGlyphs $text) -or $word -ceq $text) {
        throw "Unsupported recommendation: $word / $text"
    }
    if (!$records.Contains($word)) {
        $records[$word] = [ordered]@{
            word = $word; group = 2; py = $py; protected = $false
            items = [Collections.Generic.List[object]]::new()
        }
    }
    $record = $records[$word]
    if ($record.py -cne $py -or @($record.items | Where-Object { $_.text -ceq $text }).Count) {
        throw "Duplicate result or inconsistent pinyin: $word / $text"
    }
    $record.items.Add([ordered]@{text = $text; cuts = $cuts; enabled = ($cuts.Length -gt 0); grid = $null})
}
$rows = @($records.Values)
if ($ReadOnly) { return $rows }
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[void][IO.Directory]::CreateDirectory($Destination)
$json = ConvertTo-Json -InputObject $rows -Depth 8 -Compress
[IO.File]::WriteAllText((Join-Path $Destination 'recommended.json'), $json, $utf8)
[IO.File]::WriteAllText((Join-Path $Destination 'glyphs.json'), $ranges.Trim(), $utf8)
Write-Output "Exported $($rows.Count) recommended entries to $Destination."
