# ADX pullback reclaim

A long-only pullback strategy for BTC/USDT on 1-minute bars, written as an
Engine v2 strategy document (`strategy.json`). It only buys a dip that is
already recovering inside an established uptrend, and it refuses to chase
price that has run too far above its trend line.

## Idea

Most pullback rules buy weakness. This one buys the *reclaim*: the dip has to
end first, while the larger trend is still intact.

Entry requires all of these on the same bar close:

1. **Trend** — close above the 60-bar EMA.
2. **Trend strength** — ADX(14) above 20 and +DI above −DI, so the trend is
   directional, not just drifting.
3. **Reclaim trigger** — RSI(14) crosses back above 45 from below. That is
   the pullback ending, not the pullback itself.
4. **No chasing** — close no more than 1% above the trend EMA
   (`ind.distance` in percent), so entries near a local blow-off are skipped.

## Risk rules

- Stop is placed 1.8 × ATR(14) below the signal close, computed in the graph
  (`ind.math`: close − 1.8 × ATR) and wired to both the order's `stop` input
  and the `risk.exit` stop level, so sizing and protection use the same price.
- Position size is risk-based: 0.5% of balance at risk if the stop is hit,
  with a hard cap of 2% of balance in notional (`maxPercentOfBalance`), which
  is the binding limit on 1-minute bars where ATR is small.
- Target 2.5R, stop trailed to breakeven after 1R, 240-bar (4-hour) time stop.
- One position at a time (`onlyWhenFlat`, entry/manage phases).

## How this differs from the shipped examples

- `ema-cross` trades every EMA cross both ways with fixed size; this never
  shorts, never trades a cross of two EMAs, and sizes by risk.
- `breakout-retest` buys a range breakout; this buys a pullback reclaim
  *below* recent highs, gated by ADX/DI trend strength.
- `support-bounce` buys near the range low after a hold; this has no range
  level at all — the gates are trend, ADX, RSI reclaim and extension.

## Reproduce the backtest

From the repository root, with the .NET 10 SDK installed:

```bash
# 1. Generate the synthetic catalog (deterministic: seed 7, start price 50000,
#    5000 one-minute bars from 2025-01-01T00:01:00Z — see
#    examples/Bytex.Examples/TestData.cs RandomWalkBars defaults)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the document against that catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/budigomes-adx-pullback-reclaim/strategy.json \
  --catalog ./catalog

# 3. Run the backtest (config in this directory; paths are relative to the
#    repository root)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/budigomes-adx-pullback-reclaim/backtest.json
```

The report is written to `reports/budigomes-adx-pullback-reclaim/`;
`result.json` in this directory is the Engine's result file from that run.

Data note: the bars are the repository's own seeded synthetic random walk,
not real market data. That makes the run exactly reproducible by any
reviewer with no download, but the figures say nothing about live
performance — they only prove the document runs, trades, and respects its
risk rules. Fees are the simulated instrument's 0.1% maker/taker.

## Result (engine commit 0cc833dadc17d5e616a2109f1c7f184541184ab8)

Period 2025-01-01T00:01:00Z → 2025-01-04T11:20:00Z, 5,000 bars,
starting balances 1,000,000 USDT + 10 BTC. Figures below are copied from
`result.json`; re-running produces identical fills (only the run timestamps
and elapsed time in `result.json` differ).

| Figure | Value |
| --- | --- |
| Orders | 18 |
| Fills | 14 |
| Positions (closed / open) | 6 (6 / 0) |
| Winners / losers | 1 / 5 (win rate 16.7%) |
| Ending USDT balance | 999,695.79677381 |
| Realized PnL | −304.20322619 USDT (−0.03%) |
| Commissions | 239.95892909 USDT |
| Max drawdown | 404.44883016 USDT (0.04%) |
| Profit factor | 0.29 |
| Expectancy | −50.70 USDT |

Honest read: on this synthetic series the strategy loses a little, and
commissions (239.96 of the 304.20 loss) are most of it — six round trips at
0.1% per side on capped-but-still-large 1-minute positions. The 2%-of-balance
notional cap is what keeps that cost bounded; without it the same entries
lost 1,589.37 USDT with 1,198.77 USDT of fees. Anyone taking this further
should first move it to a higher timeframe or widen the reclaim filter so it
trades less often, rather than tuning parameters against this seed.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `trendEma` | 60 | Trend EMA period (bars) |
| `adxMin` | 20 | Minimum ADX(14) |
| `rsiReclaim` | 45 | RSI(14) level that must be reclaimed from below |
| `maxExtensionPct` | 1 | Max % above trend EMA at entry |
| `atrStopMult` | 1.8 | Stop distance in ATR(14) multiples |
| `riskPct` | 0.5 | % of balance risked per trade (notional capped at 2%) |
