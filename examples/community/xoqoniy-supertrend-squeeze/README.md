# Supertrend volatility-filtered Donchian breakout

Long-only 4-hour spot breakout strategy written as a version 2 strategy document (`strategy.json`).

## Trading idea

Raw Donchian breakouts on crypto spot markets get whipsawed during choppy drawdowns and late parabolic spikes. This strategy adds three filters before taking a breakout:

1. **Trend regime (`ind.supertrend`, 10 / 3.0):** only take long breakouts while Supertrend direction is bullish (`1`).
2. **Volatility cap (`ind.bbands`, 20 / 2.0):** require Bollinger band width to stay below `0.18` so entries do not chase blown-out volatility spikes.
3. **Volume-weighted momentum (`ind.mfi`, 14):** require Money Flow Index between `52` and `82`, confirming buying volume without entering into extreme overbought conditions.

Entry triggers on a bar close crossing above the prior 20-bar Donchian high (`excludeCurrent: true`).

## Risk and exit rules

- **Position sizing:** `riskPercent` at `1%` of free USDT balance measured against the active Supertrend line, capped at `25%` of free balance (`maxPercentOfBalance: 25`) so tight stops cannot oversize a position.
- **Protective stop:** anchored to the Supertrend level with a `0.5 * ATR(14)` buffer below it.
- **Take profit:** `3.5R` target.
- **Trailing stop:** activates after `1.0R` profit and trails `2.0 * ATR(14)` behind the bar close.
- **Time stop:** closes the position after `120` bars (20 days on 4h bars) if neither stop nor target has hit.
- **Account guards:** maximum `1` open position, `6`-bar (24h) cooldown after any losing close (`risk.cooldown`), and a `2%` daily realized loss limit (`risk.dailyLoss`).

## Market and dataset

- **Engine commit:** `9a6856b` (BYTEX Engine 1.0.1)
- **Market:** `bx-market:v2/BINANCE/BTCUSDT` (Binance Spot, default maker/taker fee 0.10%)
- **Series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`
- **Window:** `2024-01-01T00:00:00Z` to `2025-12-31T23:59:59Z` (4,386 closed 4h bars)
- **Starting balance:** `100,000 USDT` (cash account, no seed needed since data is historical)
- **Dataset CSV SHA-256:** `A9F2B091C02A6D3C2D1025A7A5369474D907F38798F5BCE334AF3588A674877D`

## How to reproduce

From the repository root, first download the 2024-2025 Binance public 4h BTCUSDT klines into `btcusdt-4h-2024-2025.csv` (using bar close time `k[6]` as `unix_ms`):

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

Build the local catalog, validate the document, and run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-btc4h-2024-2025 --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-btc4h-2024-2025 --file ./btcusdt-4h-2024-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xoqoniy-supertrend-squeeze/strategy.json --catalog ./catalog-btc4h-2024-2025
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xoqoniy-supertrend-squeeze/backtest.json --output ./reports
```

The engine writes `reports/xoqoniy-supertrend-squeeze-btc4h-2024-2025/result.json`.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed | 4,386 | 4h candles |
| Total orders | 122 | orders |
| Positions | 40 (39 closed, 1 open) | positions |
| Win rate (closed) | 51.3% (20 W / 19 L) | % |
| Starting balance | 100,000.00 | USDT |
| Ending free cash | 78,455.51 (+0.29094 BTC open) | USDT / BTC |
| Realized PnL | +4,649.33 | USDT |
| Total PnL (incl. open) | +3,955.88 (+3.96%) | USDT |
| Total commissions | 1,702.98 | USDT |
| Max drawdown | 6,155.60 (5.78%) | USDT (%) |
| Profit factor | 1.21 | ratio |
| Sharpe / Sortino | 0.32 / 0.48 | ratio |
| Expectancy | +119.89 | USDT / trade |
