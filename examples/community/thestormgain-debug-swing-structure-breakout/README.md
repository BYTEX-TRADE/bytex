# Swing structure breakout

A market-structure breakout as a strategy document. The level it breaks is
not a rolling window high but a single confirmed pivot, and it only trades
when that pivot already sits in slow-trend territory.

## Idea

- **Structure level:** the last confirmed swing high — a bar with 13 lower
  bars on each side. Unlike a Donchian channel, the level stays put until a
  new pivot forms, so a break is a structure shift rather than a window
  artifact, and minor pivots do not keep re-arming the trigger.
- **Slow-trend gate:** both price and the swing level itself must be above
  the 800-period EMA (about eight days of 15-minute bars). Shorter trend
  filters (200/400) traded roughly twice as often for worse results in this
  window; the slow gate is what keeps a long-only breakout out of a falling
  market's noise.
- **Buffer:** the close must cross 0.2% above the pivot, not just touch it.

## Entry and exit

- Entry: market buy on the breakout bar close, only while flat, with a
  240-bar (2.5-day) cooldown after a losing trade.
- Sizing: risk 1% of balance against the stop distance, capped at 25% of the
  free balance in one position.
- Stop: 1.5 x ATR(14) below the fill — a structure break that immediately
  fails should exit fast. Target: 2R. After 1.5R the stop trails to
  breakeven. Time stop: 480 bars (five days).

## Parameters

`swingStrength` 13, `trendPeriod` 800, `atrMult` 1.5, `targetR` 2,
`riskPct` 1. A sweep over the same window (strength 5/8/13/21, trend
200/400/800, ATR 1.5/2/2.5, target 2/3R) is negative throughout this
downtrend; stronger pivots, the slower trend gate and the tighter stop each
helped consistently, and the defaults sit in that least-bad neighbourhood
rather than on a spike. Treat the result as "small controlled losses while
long breakouts fought a -24% tape", not as an edge claim.

## Result (see `result.json`)

15 positions (5 winners), 45 orders, flat at the end. Final balance
99,281.61 USDT from 100,000 (**-718.39 USDT, -0.72%**), max drawdown
1,252.21 USDT (1.25%), fees 724.30 USDT, profit factor 0.51, expectancy
-47.89 USDT per position.

## Data and reproduction

Market data is real, archived public data: OKX spot `BTC-USDT`, 15-minute
candles, 2026-09-01T00:00Z to 2026-12-01T00:00Z (8,736 bars, no gaps), fetched
from the OKX public `history-candles` API (no key needed). The CSV used here
(`timestamp,open,high,low,close,volume`, unix milliseconds) has SHA-256
`d8ef486eb3a919b92a81bf93f3aad9aa12db2185b0ad7cce7daa671ca3e5cd5b`.
BTC fell about 24% over this window (roughly 78,700 to 59,600 USDT), so a
long-only strategy is being tested against a downtrend; judge the drawdown
and trade count alongside the P&L.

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
  --document examples/community/thestormgain-debug-swing-structure-breakout/strategy.json --catalog ./catalog

# 3. Run the backtest (writes reports/swing-structure-breakout/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/thestormgain-debug-swing-structure-breakout/backtest.json --output ./reports
```

`backtest.json` starts a simulated OKX cash account with 100,000 USDT, no BTC,
and the instrument's own maker/taker fees from the catalog. The submitted
`result.json` is the output of that exact configuration; rerunning it
reproduces the figures below exactly (verified twice, identical positions,
orders and currency statistics). Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
