# Donchian volatility-parity breakout (C# plugin strategy)

Long-only compiled C# strategy plugin for `BTCUSDT` 4-hour spot candles (`DonchianVolatilityParity.cs`).

## Trading idea

This strategy adapts classic Turtle-style 55/20 Donchian breakouts for spot crypto using volume confirmation and inverse-volatility position sizing:

1. **Breakout trigger:** bar close breaks above the prior 55-bar Donchian high (`DonchianChannel(55, excludeCurrent: true)`).
2. **Macro trend filter:** close must sit above the 100-bar EMA (`ExponentialMovingAverage(100)`) while the EMA slope is positive.
3. **Volume accumulation filter:** `OnBalanceVolume` must be above its own 20-bar `SimpleMovingAverage`, skipping breakouts on falling cumulative volume.

## Position sizing and risk rules

- **Inverse-volatility sizing:** each trade sizes `quantity = (freeQuote * 1.0%) / (2.0 * ATR(14))`, capped at `30%` of free USDT balance and floored to the instrument's `SizeIncrement`.
- **Initial stop:** `entryPrice - 2.0 * ATR(14)`.
- **Chandelier trailing exit:** tracks the highest bar high since entry (`highestHigh`) and exits on bar close at or below `max(initialStop, highestHigh - 3.0 * ATR(14))` or below the prior 20-bar Donchian low (`DonchianChannel(20, excludeCurrent: true)`).
- **Loss cooldown:** skips new entries for `6` bars (24 hours) after any losing position closes.
- **Drawdown circuit breaker:** stops opening new positions if free quote balance falls `12%` or more below its running peak.

## Market and dataset

- **Engine commit:** `9a6856b` (BYTEX Engine 1.0.1)
- **Market:** `bx-market:v2/BINANCE/BTCUSDT` (Binance Spot, default maker/taker fee 0.10%)
- **Series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`
- **Window:** `2024-01-01T00:00:00Z` to `2025-12-31T23:59:59Z` (4,386 closed 4h bars)
- **Starting balance:** `100,000 USDT` (cash account, no seed needed since data is historical)
- **Dataset CSV SHA-256:** `A9F2B091C02A6D3C2D1025A7A5369474D907F38798F5BCE334AF3588A674877D`

## How to build and reproduce

From the repository root, build the plugin assembly and copy it into `./plugins/xoqoniy-donchian/`:

```sh
dotnet build examples/community/xoqoniy-donchian-vol-parity/XoqoniyDonchianVolParity.csproj --configuration Release
mkdir -p ./plugins/xoqoniy-donchian
cp examples/community/xoqoniy-donchian-vol-parity/bin/Release/net10.0/XoqoniyDonchianVolParity.dll ./plugins/xoqoniy-donchian/
```

Download the 2024-2025 Binance public 4h BTCUSDT klines into `btcusdt-4h-2024-2025.csv` (using bar close time `k[6]` as `unix_ms`):

```powershell
$rows = New-Object System.Collections.Generic.List[string]
$rows.Add("timestamp,open,high,low,close,volume")
$start = [DateTimeOffset]::Parse("2024-01-01T00:00:00Z").ToUnixTimeMilliseconds()
$end = [DateTimeOffset]::Parse("2025-12-31T23:59:59Z").ToUnixTimeMilliseconds()
$cur = $start
while ($cur -le $end) {
  $batch = Invoke-RestMethod "https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h&startTime=$cur&endTime=$end&limit=1000"
  if ($batch.Count -eq 0) { break }
  foreach ($k in $batch) { $rows.Add("$($k[6]),$($k[1]),$($k[2]),$($k[3]),$($k[4]),$($k[5])") }
  $cur = [int64]$batch[$batch.Count - 1][0] + 14400000
}
[System.IO.File]::WriteAllLines("btcusdt-4h-2024-2025.csv", $rows, (New-Object System.Text.UTF8Encoding($false)))
Get-FileHash btcusdt-4h-2024-2025.csv -Algorithm SHA256
```

Import the catalog and run the backtest with `--plugins ./plugins`:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-btc4h-2024-2025 --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-btc4h-2024-2025 --file ./btcusdt-4h-2024-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/xoqoniy-donchian-vol-parity/backtest.json --output ./reports
```

The engine writes `reports/xoqoniy-donchian-vol-parity-btc4h-2024-2025/result.json`.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed | 4,386 | 4h candles |
| Total orders | 74 | orders |
| Positions | 37 (37 closed, 0 open) | positions |
| Win rate | 37.8% (14 W / 23 L) | % |
| Starting balance | 100,000.00 | USDT |
| Ending balance | 106,945.02 | USDT |
| Total realized PnL | +6,945.02 (+6.95%) | USDT |
| Total commissions | 2,334.20 | USDT |
| Max drawdown | 10,237.90 (9.17%) | USDT (%) |
| Profit factor | 1.35 | ratio |
| Sharpe / Sortino | 0.39 / 0.60 | ratio |
| Expectancy | +187.70 | USDT / trade |
| Largest winner / loser | +8,060.84 / -1,645.20 | USDT |
