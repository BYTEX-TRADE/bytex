# Squeeze breakout

A volatility-regime breakout. Channel breakouts fail most often when they are
chased after volatility has already expanded; this document only takes the
break when volatility was compressed going into it, so the break is a release
rather than a chase.

## Idea

- **Compression:** the z-score of Bollinger bandwidth (50-period bands,
  bandwidth measured over 200 bars) below -0.5 — the market has been
  unusually quiet relative to its own recent history.
- **Release:** close crosses above the 80-bar Donchian upper band (current
  bar excluded, so the cross is real).
- **No chasing:** RSI(14) below 75 at the break.

## Entry and exit

- Entry: market buy on the breakout bar close when compression and the RSI
  guard also hold, only while flat, with a 60-bar cooldown after a losing
  trade.
- Sizing: risk 1% of balance against the stop distance, capped at 25% of the
  free balance in one position.
- Stop: 2 x ATR(14) below the fill. Target: 2.5R. After 1R the stop trails
  2 x ATR behind the close, so a genuine expansion run is given room.

## Parameters

`channelPeriod` 80, `bbPeriod` 50, `widthZPeriod` 200, `widthZMax` -0.5,
`rsiMax` 75, `atrMult` 2, `riskPct` 1. A sweep over the same window
(channel 30/50/80, bandwidth z cap -0.5/0/+0.5, ATR 1.5/2/3) shows the
compression filter and the longer channel both help monotonically — fewer,
better breaks — which is why the defaults sit at that end; the window is a
-24% downtrend, so long breakouts are fighting the tape throughout.

## Result (see `result.json`)

14 positions, 42 orders. Final balance 99,292.69 USDT from 100,000
(**-707.31 USDT, -0.71%**), max drawdown 999.83 USDT (1.00%), fees
682.70 USDT, profit factor 0.47. Small, controlled losses in a falling
market; the compression filter kept it out of most false breaks.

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
  --document examples/community/thestormgain-debug-squeeze-breakout/strategy.json --catalog ./catalog

# 3. Run the backtest (writes reports/squeeze-breakout/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/thestormgain-debug-squeeze-breakout/backtest.json --output ./reports
```

`backtest.json` starts a simulated OKX cash account with 100,000 USDT, no BTC,
and the instrument's own maker/taker fees from the catalog. The submitted
`result.json` is the output of that exact configuration; rerunning it
reproduces the figures below exactly (verified twice, byte-identical apart
from run timestamps). Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
