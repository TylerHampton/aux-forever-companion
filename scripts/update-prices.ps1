# auxForever Plain-Text Price Updater (download only, numbers only)
# Zero-EXE alternative: read every line in Notepad before running.
param(
    [string]$WoWFolder = "C:\Program Files (x86)\World of Warcraft\_forever_",
    [string]$Region    = "us",
    [string]$Market    = "normal-alliance"
)

$ErrorActionPreference = "Stop"
if ([int][Net.ServicePointManager]::SecurityProtocol -ne 0) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
}
if ($Region -notmatch '^[a-z]{2,4}$' -or $Market -notmatch '^[a-z0-9-]+$') { throw "Invalid region or market." }
$FullWoW = [System.IO.Path]::GetFullPath($WoWFolder.Trim())
if ($FullWoW -match '(^|\\)WTF($|\\)|SavedVariables') { throw "Refused to write inside WTF or SavedVariables." }

$Url    = "https://raw.githubusercontent.com/TylerHampton/aux-forever-companion/data/$Region/$Market.json"
$OutDir = Join-Path $FullWoW "Interface\AddOns\auxForever_AppData"

# 1. Plain HTTPS GET download (nothing uploaded, redirects disabled, 16 MB cap)
$resp = Invoke-WebRequest -Uri $Url -Method Get -MaximumRedirection 0 -UseBasicParsing
if ($resp.Content.Length -gt 16777216) { throw "Response exceeds 16 MB safety cap." }
$data = $resp.Content | ConvertFrom-Json
if ([int]$data.v -ne 1 -or $data.r -ne $Region -or $data.m -ne $Market) { throw "Unexpected snapshot schema, region, or market." }

# 2. Validate every field as a strict integer and build static Lua data locally
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("-- Generated locally by update-prices.ps1 (plain numeric data only)")
$lines.Add("AUX_COMPANION_DATA = {")
$lines.Add("  version = 1, region = `"$Region`", updated = $([int64]$data.u),")
$lines.Add("  markets = { [`"$Market`"] = { house = $([int]$data.h), updated = $([int64]$data.u), count = $([int]$data.n), items = {")
$count = 0
foreach ($p in $data.i.PSObject.Properties) {
    if ($p.Name -notmatch '^[1-9][0-9]*$') { throw "Invalid item ID: $($p.Name)" }
    $id = [int]$p.Name; $v = $p.Value
    if ($v.Count -ne 5) { throw "Invalid item record for $id" }
    foreach ($x in $v) { if ($x -isnot [int] -and $x -isnot [int64]) { throw "Non-integer value for $id" } }
    $m = [int64]$v[0]; $l = [int64]$v[1]; $u = [int64]$v[2]; $q = [int64]$v[3]; $d = [int]$v[4]
    if ($m -le 0 -or $l -le 0 -or $u -le 0 -or $q -lt 0 -or $d -lt 1 -or $d -gt 365) { throw "Out-of-range price for $id" }
    $lines.Add("    [$id] = { $m, $l, $u, $q, $d },")
    $count++
}
if ($count -ne [int]$data.n) { throw "Item count mismatch: declared $($data.n), parsed $count." }
$lines.Add("  } } }")
$lines.Add("}")

# 3. Write only auxForever_AppData.toc and prices.lua atomically
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$toc = "## Interface: 16001`n## Title: auxForever AppData`n## Notes: Local hourly price table.`n## Version: 1.0.0`n`nprices.lua`n"
$tocTmp = Join-Path $OutDir "auxForever_AppData.toc.tmp"
[System.IO.File]::WriteAllText($tocTmp, $toc, $utf8NoBom)
Move-Item -Force -Path $tocTmp -Destination (Join-Path $OutDir "auxForever_AppData.toc")
$tmp = Join-Path $OutDir "prices.lua.tmp"
[System.IO.File]::WriteAllLines($tmp, $lines, $utf8NoBom)
Move-Item -Force -Path $tmp -Destination (Join-Path $OutDir "prices.lua")
Write-Host "Updated $count items for $Region/$Market. Type /reload in WoW."
