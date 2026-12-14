# Z-score mean reversion

Buys statistical stretch, not strength. When price has dislocated far below
its rolling mean and momentum confirms oversold, it buys the dislocation and
sells the snap back to the mean.

## Idea

- **Stretch:** z-score of the close over 100 bars (15-minute bars, about a
  day) below -2.5 — price is two and a half standard deviations under its
  own mean.
- **Confirmation:** RSI(14) below 30, so the move is exhausted, not merely
  drifting down.

## Entry and exit

- Entry: market buy when both hold on a bar close, only while flat, with a
  30-bar cooldown after a losing trade.
- Sizing: risk 1% of balance against the stop distance, capped at 25% of the
  free balance in one position.
- Target: the Bollinger middle band (100-period) — the mean the z-score
  measured the stretch from. Stop: 2.5 x ATR(14) below the fill, wide enough
  that ordinary noise does not shake the trade out before the reversion.
  Time stop after 240 bars (2.5 days): if the snap back has not come, the
  thesis is wrong.

## Parameters

`zPeriod` 100, `zEntry` -2.5, `rsiPeriod` 14, `rsiMax` 30, `bbPeriod` 100,
`atrMult` 2.5, `riskPct` 1. A sweep over the same window (z-entry
-2/-2.5/-3, ATR 1.5/2.5, RSI cap 30/35) loses in every cell — catching a
falling market long-only is what this window punishes — and the defaults are
the least-bad, most selective corner rather than a fitted optimum.

## Result (see `result.json`)

33 positions, 100 orders. Final balance 99,330.46 USDT from 100,000
(**-669.54 USDT, -0.67%**), max drawdown 3,257.03 USDT (3.23%), fees
1,589.56 USDT, profit factor 0.89. Against a -24% market that is capital
preservation, not profit; the strategy needs a ranging regime to earn.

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
  --document examples/community/thestormgain-debug-zscore-mean-reversion/strategy.json --catalog ./catalog

# 3. Run the backtest (writes reports/zscore-mean-reversion/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/thestormgain-debug-zscore-mean-reversion/backtest.json --output ./reports
```

`backtest.json` starts a simulated OKX cash account with 100,000 USDT, no BTC,
and the instrument's own maker/taker fees from the catalog. The submitted
`result.json` is the output of that exact configuration; rerunning it
reproduces the figures below exactly (verified twice, byte-identical apart
from run timestamps). Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
