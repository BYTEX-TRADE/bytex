# ADX trend pullback

A trend-following pullback entry as a strategy document. It only buys when
three things agree the market is trending up, and it buys the dip inside that
trend rather than chasing strength.

## Idea

- **Regime:** close above the 200-period EMA (15-minute bars, so roughly two
  days of trend).
- **Trend strength:** ADX(14) above 20 with +DI above -DI, so the move has
  direction, not just noise.
- **Pullback trigger:** RSI(14) recovering back up through 50 — the dip is
  over and momentum has turned back in the trend's favour.

## Entry and exit

- Entry: market buy when all three conditions hold on a bar close, only while
  flat, with a 60-bar cooldown after a losing trade.
- Sizing: risk 1% of balance against the stop distance, capped at 25% of the
  free balance in one position.
- Stop: 2 x ATR(14) below the fill. Target: 3R. After 1.5R the stop trails
  to breakeven. No time stop; a trend trade is allowed to run.

## Parameters

`trendPeriod` 200, `adxPeriod` 14, `adxMin` 20, `rsiPeriod` 14,
`rsiTrigger` 50, `atrMult` 2, `riskPct` 1. These are round, textbook values;
a small parameter sweep over the same window (ADX 20/25/30, ATR 1.5/2/3, RSI
trigger 40/45/50) is mostly negative in this downtrend, and the defaults sit
in the least-bad neighbourhood rather than on a spike — treat the result as
"survived a -24% market", not as an edge claim.

## Result (see `result.json`)

24 positions, 72 orders. Final balance 100,577.41 USDT from 100,000
(**+577.41 USDT, +0.58%**), max drawdown 844.91 USDT (0.84%), fees
1,157.06 USDT, profit factor 1.29, expectancy +24.06 USDT per position.

## Data and reproduction

Market data is real, archived public data: OKX spot `BTC-USDT`, 15-minute
candles, 2026-09-01T00:00Z to 2026-12-01T00:00Z (8,736 bars, no gaps), fetched
from the OKX public `history-candles` API (no key needed). The CSV used here
(`timestamp,open,high,low,close,volume`, unix milliseconds) has SHA-256
`d8ef486eb3a919b92a81bf93f3aad9aa12db2185b0ad7cce7daa671ca3e5cd5b`.
BTC fell about 24% over this window, so a long-only strategy is being tested
against a downtrend; judge the drawdown and trade count alongside the P&L.

From the repository root:

```sh
# 1. Prepare the catalog (instrument definitions from OKX, then the bars)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-okx-15m.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/minute/15/last/provider \
  --timestamp-format unix_ms

# 2. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/thestormgain-debug-adx-trend-pullback/strategy.json --catalog ./catalog

# 3. Run the backtest (writes reports/adx-trend-pullback/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/thestormgain-debug-adx-trend-pullback/backtest.json --output ./reports
```

`backtest.json` starts a simulated OKX cash account with 100,000 USDT, no BTC,
and the instrument's own maker/taker fees from the catalog. The submitted
`result.json` is the output of that exact configuration; rerunning it
reproduces the figures below exactly (verified twice, byte-identical apart
from run timestamps). Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
