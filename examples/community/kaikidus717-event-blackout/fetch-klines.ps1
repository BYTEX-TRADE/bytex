# Downloads Binance public 1-hour BTCUSDT klines, verifies every archive against the
# SHA-256 Binance publishes beside it, and imports them into a local catalog.
# The PowerShell twin of fetch-klines.sh; run it from the repository root.
#
#   powershell -File examples/community/kaikidus717-event-blackout/fetch-klines.ps1
#
# Requires: curl.exe, dotnet SDK 10. Reviewers who already have the CLI built can set
# $cli to src\Bytex.Cli\bin\Release\net10.0\bytex.dll to avoid a rebuild per month.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repo = (Get-Location).Path
$out = "data\binance-1h"
$catalog = ".\catalog"
$instrument = "bx-market:v2/BINANCE/BTCUSDT"
$series = "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider"
$cli = "src\Bytex.Cli\bin\Release\net10.0\bytex.dll"

New-Item -ItemType Directory -Force -Path $out | Out-Null
$sumFile = Join-Path $out "checksums.sha256"
if (Test-Path $sumFile) { Remove-Item $sumFile -Force }

# the instrument definition: the venue's own, or a local file if Binance is geo-blocked
if (-not (Test-Path $catalog)) {
    dotnet $cli catalog fetch-instruments --path $catalog --venue BINANCE --quote USDT
}

$months = @()
foreach ($y in 2023..2026) {
    $last = if ($y -eq 2026) { 11 } else { 12 }
    foreach ($m in 1..$last) { $months += ('{0}-{1:00}' -f $y, $m) }
}

foreach ($t in $months) {
    $zip = Join-Path $out "BTCUSDT-1h-$t.zip"
    $csv = Join-Path $out "BTCUSDT-1h-$t.csv"
    if (-not (Test-Path $csv)) {
        if (-not (Test-Path $zip)) {
            $url = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$t.zip"
            curl.exe -sSL --retry 3 -o $zip $url
            curl.exe -sSL --retry 3 -o "$zip.CHECKSUM" "$url.CHECKSUM"
        }
        $expected = ((Get-Content "$zip.CHECKSUM" -Raw) -split '\s+')[0].Trim().ToLower()
        $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
        if ($expected -ne $actual) { throw "CHECKSUM MISMATCH for $t ($expected != $actual)" }
        "$actual  BTCUSDT-1h-$t.zip" | Add-Content $sumFile
        Expand-Archive -LiteralPath $zip -DestinationPath $out -Force
        Remove-Item -LiteralPath $zip -Force
    }

    # Binance's monthly 1h CSV has no header; 2025 and later archives use microseconds.
    $fmt = if ([int]$t.Substring(0, 4) -le 2024) { 'unix_ms' } else { 'unix_us' }
    dotnet $cli catalog import-csv --path $catalog --file $csv --kind bars `
        --instrument $instrument --candle-series $series --timestamp-format $fmt `
        --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
}

dotnet $cli catalog check --path $catalog
