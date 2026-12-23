# Long-range breakout, fee-aware

Hypothesis: on one-minute bars most breakouts are noise, and the fees on
chasing them are the real strategy. A close above the high of a full
hour of bars, in a market that is actually moving, is a rarer and more
meaningful event — rare enough that each position has room to cover its
commission.

## Idea

This document adapts the general range-breakout pattern (the shipped
`breakout-retest` example is the learning template) and changes the
parts that bleed fees:

- Range lookback 60 bars instead of 20, so entries are hourly-range
  breakouts, not every local wiggle.
- ADX(14) must be above 15 (the market is moving, not chopping) and
  RSI(14) below 65 (not already exhausted).
- Sizing is riskPercent 1% **capped at 10% of balance** — an uncapped
  risk-percent size against a distant stop is how commission ends up
  larger than the edge.
- A `risk.cooldown` node blocks re-entry for 360 bars after any close.
- Exit: stop under the range low minus 0.5 x ATR(14), target 2.5R,
  breakeven trail after 1R, 360-bar time stop.

Parameters (`lookback`, `adxMin`, `rsiCap`, `bufferAtr`, `riskPct`,
`cooldownBars`) are document parameters and can be swept without
editing the graph.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zainumq-long-range-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zainumq-long-range-breakout/backtest.json --output ./reports
```

SIM venue, starting balances 1,000,000 USDT + 10 BTC, synthetic sample
catalog (5,000 one-minute bars, 2025-01-01 to 2025-01-04), Engine
commit `1aa9c57`. The submitted `result.json` is the Engine output of
exactly this run.

## Result (synthetic sample data — read honestly)

Validation: `valid (0 warnings)`.

| Figure (USDT unless stated) | Value |
| --- | --- |
| Orders / positions (closed + open) | 13 / 4 (4 + 0) |
| Fills | 33 |
| Win rate | 25.0% (1 winner, 3 losers) |
| Ending USDT balance | 1,000,209.99 |
| Total PnL | +209.99 (+0.02%) |
| Commissions | 800.26 |
| Max drawdown | 2,356.97 (0.24%) |
| Profit factor | 1.13 |

Four positions on synthetic data prove nothing about profitability.
What the run does show is the fee profile the design aimed for: 13
orders and 800 USDT of commission over 5,000 bars, instead of the
hundreds of orders a short-range breakout takes on the same sample.
Parameters were chosen from a small set of variants tried on this same
sample (longer ranges traded once or lost; an ADX floor of 20 filtered
out every entry), so treat the positive sign as luck until it survives
data it was not tuned on.

AI disclosure: AI-assisted drafting; the document was run and verified
by me before submission.
