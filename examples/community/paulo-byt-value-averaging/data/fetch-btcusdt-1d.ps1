# Downloads Binance BTCUSDT spot daily candles for 2022-01-01 00:00 UTC to 2025-12-31 23:59:59.999 UTC from
# Binance's public market-data endpoint and writes them as the CSV that `bytex catalog import-csv` reads.
#
# Run with Windows PowerShell 5.1; written to work in PowerShell 7 (pwsh) too, not tested there. The folder of
# -OutFile must exist.
#   powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/data/fetch-btcusdt-1d.ps1 -OutFile ./data/btcusdt-1d-2022-2025.csv
#
# Each row is stamped the way Bytex's own Binance adapter stamps a candle: at its close time + 1 ms, which for a
# daily candle is 00:00 UTC of the next day (src/Bytex.Adapters.Binance/BinanceHistory.cs). Prices and volumes are
# written exactly as Binance sent them, as text, and lines end in LF, so the file and its SHA-256 are the same on
# every machine.
param(
    [string] $OutFile = './btcusdt-1d-2022-2025.csv',
    [string] $BaseUrl = 'https://data-api.binance.vision'
)

$ErrorActionPreference = 'Stop'
$startMs = [long]1640995200000      # 2022-01-01T00:00:00Z, open time of the first candle
$endMs = [long]1767225599999        # 2025-12-31T23:59:59.999Z, close time of the last candle
$dayMs = [long]86400000
$expected = 1461                    # 365 + 365 + 366 + 365 days

$rows = New-Object System.Collections.Generic.List[string]
$rows.Add('timestamp,open,high,low,close,volume')
$cursor = $startMs
$previousOpen = $null
while ($cursor -le $endMs) {
    $url = "$BaseUrl/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=$cursor&endTime=$endMs&limit=1000"
    $page = Invoke-RestMethod -Uri $url -Method Get -TimeoutSec 60
    if ($null -eq $page -or @($page).Count -eq 0) { break }
    foreach ($k in $page) {
        $open = [long]$k[0]
        if ($null -eq $previousOpen -and $open -ne $startMs) {
            throw "The first candle opens at $open, not at $startMs (2022-01-01T00:00:00Z)."
        }
        if ($null -ne $previousOpen -and $open -ne $previousOpen + $dayMs) {
            throw "Gap or overlap in the data: a candle opens at $open after one that opened at $previousOpen."
        }
        $previousOpen = $open
        $stamp = [long]$k[6] + 1     # close time + 1 ms
        $rows.Add(('{0},{1},{2},{3},{4},{5}' -f $stamp, $k[1], $k[2], $k[3], $k[4], $k[5]))
    }
    $cursor = $previousOpen + $dayMs
}

$candles = $rows.Count - 1
if ($candles -ne $expected) { throw "Expected $expected daily candles, got $candles." }

$path = [System.IO.Path]::GetFullPath($OutFile)
[System.IO.File]::WriteAllText($path, ($rows -join "`n") + "`n", (New-Object System.Text.UTF8Encoding $false))
$hash = (Get-FileHash -Algorithm SHA256 -Path $path).Hash.ToLowerInvariant()
"Wrote $candles candles to $path"
"SHA-256: $hash"
