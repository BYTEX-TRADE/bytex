# ETH ADX-filtered Bollinger lower-band reclaim

Long-only 4-hour mean-reversion strategy for `ETHUSDT` written as a version 2 strategy document (`strategy.json`).

## Trading idea

Mean-reversion entries fail fastest during directional selloffs. This strategy restricts lower-band fades to low-trend regimes and waits for a bullish reclaim candle before entering:

1. **Non-trending regime (`ind.adx`, 14):** require ADX below `28` so entries stay out of strong directional downtrends.
2. **Band reclaim (`ind.bbands`, 20 / 2.0):** wait for bar close to cross back above the lower Bollinger Band (`cond.cross`, `barClose`).
3. **Oversold confirmation (`ind.rsi`, 14) and bullish candle:** require RSI below `45` and `close > open` on the reclaim bar.

## Risk and exit rules

- **Position sizing:** `riskPercent` at `1%` of free USDT balance measured against an entry-minus-`2.0 * ATR(14)` stop (`ind.math`), capped at `25%` of free balance (`maxPercentOfBalance: 25`).
- **Protective stop:** `2.0 * ATR(14)` below the entry fill.
- **Take profit:** `2.0R` target.
- **Breakeven trail:** moves stop to entry + `0.1%` once the trade reaches `1.0R` profit.
- **Time stop:** closes the position after `30` bars (5 days on 4h bars) if neither stop nor target triggers.
- **Account guards:** maximum `1` open position, `6`-bar (24h) cooldown after a losing close (`risk.cooldown`), and a `2%` daily realized loss limit (`risk.dailyLoss`).

## Market and dataset

- **Engine commit:** `9a6856b` (BYTEX Engine 1.0.1)
- **Market:** `bx-market:v2/BINANCE/ETHUSDT` (Binance Spot, default maker/taker fee 0.10%)
- **Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider`
- **Window:** `2024-01-01T00:00:00Z` to `2025-12-31T23:59:59Z` (4,386 closed 4h bars)
- **Starting balance:** `100,000 USDT` (cash account, no seed needed since data is historical)
- **Dataset CSV SHA-256:** `8EEF785E466D734A12096D8B75812006D77530EADD52631D3864968F75B86FB6`

## How to reproduce

From the repository root, download the 2024-2025 Binance public 4h ETHUSDT klines into `ethusdt-4h-2024-2025.csv` (using bar close time `k[6]` as `unix_ms`):

```powershell
$rows = New-Object System.Collections.Generic.List[string]
$rows.Add("timestamp,open,high,low,close,volume")
$start = [DateTimeOffset]::Parse("2024-01-01T00:00:00Z").ToUnixTimeMilliseconds()
$end = [DateTimeOffset]::Parse("2025-12-31T23:59:59Z").ToUnixTimeMilliseconds()
$cur = $start
while ($cur -le $end) {
  $batch = Invoke-RestMethod "https://api.binance.com/api/v3/klines?symbol=ETHUSDT&interval=4h&startTime=$cur&endTime=$end&limit=1000"
  if ($batch.Count -eq 0) { break }
  foreach ($k in $batch) { $rows.Add("$($k[6]),$($k[1]),$($k[2]),$($k[3]),$($k[4]),$($k[5])") }
  $cur = [int64]$batch[$batch.Count - 1][0] + 14400000
}
[System.IO.File]::WriteAllLines("ethusdt-4h-2024-2025.csv", $rows, (New-Object System.Text.UTF8Encoding($false)))
Get-FileHash ethusdt-4h-2024-2025.csv -Algorithm SHA256
```

Build the local catalog, validate the document, and run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-eth4h-2024-2025 --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-eth4h-2024-2025 --file ./ethusdt-4h-2024-2025.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xoqoniy-eth-adx-reversion/strategy.json --catalog ./catalog-eth4h-2024-2025
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xoqoniy-eth-adx-reversion/backtest.json --output ./reports
```

The engine writes `reports/xoqoniy-eth-adx-reversion-eth4h-2024-2025/result.json`.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed | 4,386 | 4h candles |
| Total orders | 123 | orders |
| Positions | 38 (38 closed, 0 open) | positions |
| Win rate | 31.6% (12 W / 26 L) | % |
| Starting balance | 100,000.00 | USDT |
| Ending balance | 99,564.16 | USDT |
| Net realized PnL | -435.84 (-0.44%) | USDT |
| Total commissions | 1,643.41 | USDT |
| Gross PnL before fees | +1,207.57 | USDT |
| Max drawdown | 8,342.15 (8.32%) | USDT (%) |
| Profit factor | 0.97 | ratio |
| Sharpe / Sortino | -0.02 / -0.03 | ratio |
| Expectancy | -11.47 | USDT / trade |
