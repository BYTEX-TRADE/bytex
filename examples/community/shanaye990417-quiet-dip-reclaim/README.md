# Quiet dip reclaim

Mean reversion, but only inside an uptrend. The shipped examples follow a
trend (EMA cross), buy a breakout (breakout-retest) or buy support in a range
(support-bounce). This one does the opposite trade in a trending market: it
buys a statistically stretched dip and sells the snap back to the mean, and it
refuses to catch a dip in a downtrend.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT`, one-minute bars (`last`, provider).
- Backtest/sandbox only as submitted. No venue account, no API key, no live
  orders. This is not investment advice; the synthetic series below is a
  seeded random walk, so any figures describe the engine run, not a market edge.

## Entry (all four, on a bar close, only when flat)

1. Close below the lower Bollinger band (`ind.bbands`, period 20, k = 2).
2. RSI(14) below 35 — the dip is oversold, not just wide.
3. Close above EMA(100) — the slow trend is still up; dips in a downtrend are
   skipped entirely.
4. `risk.cooldown` is clear: no entry for 60 bars after a losing close.

## Exit and risk

- Target: the Bollinger middle band level (`risk.exit`, `target.unit = level`).
- Stop: 1.8 × ATR(14) below the fill (`stop.anchor = entry`, ATR offset).
- Time stop: 240 bars, so a dip that never reclaims does not sit open.
- No trailing stop. One position at a time (`onlyWhenFlat`, entry/manage phases).
- Sizing: 2% of balance per trade, capped at 2% of balance
  (`percentOfBalance` + `maxPercentOfBalance`).

Parameters (`bbPeriod`, `bbK`, `rsiPeriod`, `rsiCap`, `trendPeriod`,
`atrStop`, `sizePct`) are document parameters and can be swept; the defaults
above are what `backtest.json` runs (no overrides).

## Reproduce

Requires the .NET 10 SDK (`global.json`: 10.0.100, `latestFeature`).
From the repository root, with this directory at
`examples/community/shanaye990417-quiet-dip-reclaim/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shanaye990417-quiet-dip-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/shanaye990417-quiet-dip-reclaim/backtest.json --output ./reports
```

Data: the examples project's synthetic catalog — 5,000 one-minute SIM BTCUSDT
bars from its seeded random walk (seed 7, start price 50,000; see
`examples/Bytex.Examples/TestData.cs`). Starting balances 1,000,000 USDT and
10 BTC, cash account on SIM; fees/fills are the simulated venue's defaults for
that configuration. The Engine writes `reports/quiet-dip-reclaim/result.json`;
copy that file over `result.json` here and check fills, final account value
(USDT) and maximum drawdown against it before submitting.

## Status of the submitted result

`result.json` here is the Engine output from the commands above, run on
Ubuntu 24.04 x86_64 with .NET SDK 10.0.405 at Engine commit
0cc833dadc17d5e616a2109f1c7f184541184ab8. Validation:
`Quiet dip reclaim: valid (0 warnings)`. Figures a reviewer can check
(USDT): 12 fills (15 orders), 5 closed positions, final account value
999,629.04 (start 1,000,000), PnL -370.96 (-0.04%), fees 199.89,
maximum drawdown 409.23 (0.04%). This is a synthetic random walk, not
market data; nothing here claims a return.

AI assistance was used to draft this strategy and README; the commands above
are the check a reviewer can rerun.
