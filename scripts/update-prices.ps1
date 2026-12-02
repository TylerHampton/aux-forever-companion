# auxForever Plain-Text Price Updater (download only, numbers only)
# Zero-EXE alternative: read every line in Notepad before running.
param(
    [string]$WoWFolder = "C:\Program Files (x86)\World of Warcraft\_forever_",
    [string]$Region    = "us",
    [string]$Market    = "normal-alliance"
)

$ErrorActionPreference = "Stop"
if ($Region -notmatch '^[a-z]{2,4}$' -or $Market -notmatch '^[a-z0-9-]+$') { throw "Invalid region or market." }
if ($WoWFolder -match 'WTF|SavedVariables') { throw "Refused to write inside WTF or SavedVariables." }

$Url    = "https://raw.githubusercontent.com/TylerHampton/aux-forever-companion/data/$Region/$Market.json"
$OutDir = Join-Path $WoWFolder "Interface\AddOns\auxForever_AppData"

# 1. Plain HTTPS GET download (nothing uploaded, redirects disabled)
$data = Invoke-RestMethod -Uri $Url -Method Get -MaximumRedirection 0
if ([int]$data.v -ne 1) { throw "Unsupported schema version." }

# 2. Validate every field as a plain integer and build static Lua data locally
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("-- Generated locally by update-prices.ps1 (plain numeric data only)")
$lines.Add("AUX_COMPANION_DATA = {")
$lines.Add("  version = 1, region = `"$Region`", updated = $([int64]$data.u),")
$lines.Add("  markets = { [`"$Market`"] = { house = $([int]$data.h), updated = $([int64]$data.u), count = $([int]$data.n), items = {")
foreach ($p in $data.i.PSObject.Properties) {
    $id = [int]$p.Name; $v = $p.Value
    if ($id -le 0 -or $v.Count -ne 5) { throw "Invalid item record for $id" }
    $m = [int64]$v[0]; $l = [int64]$v[1]; $u = [int64]$v[2]; $q = [int64]$v[3]; $d = [int]$v[4]
    if ($m -le 0 -or $l -le 0 -or $u -le 0 -or $q -lt 0 -or $d -lt 1) { throw "Out-of-range price for $id" }
    $lines.Add("    [$id] = { $m, $l, $u, $q, $d },")
}
$lines.Add("  } } }")
$lines.Add("}")

# 3. Write only auxForever_AppData.toc and prices.lua atomically
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$toc = "## Interface: 16001`n## Title: auxForever AppData`n## Notes: Local hourly price table.`n## Version: 1.0.0`n`nprices.lua`n"
[System.IO.File]::WriteAllText((Join-Path $OutDir "auxForever_AppData.toc"), $toc, $utf8NoBom)
$tmp = Join-Path $OutDir "prices.lua.tmp"
$dst = Join-Path $OutDir "prices.lua"
[System.IO.File]::WriteAllLines($tmp, $lines, $utf8NoBom)
Move-Item -Force -Path $tmp -Destination $dst
Write-Host "Updated $([int]$data.n) items for $Region/$Market. Type /reload in WoW."
