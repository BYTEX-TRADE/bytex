# Fibonacci swing reclaim in an uptrend

A pullback strategy as a version 2 strategy document (`strategy.json`), for the
community strategy track. It is not a breakout and not a moving-average cross:
the entry is a reclaim of a Fibonacci retracement level inside an existing
uptrend.

## Idea

The last confirmed swing high and swing low (`level.swing`, strength 10)
define the most recent up-move. `level.fib` (direction `up`) turns that move
into retracement levels. The strategy buys only when all of these hold on a
bar close:

1. **Reclaim** — the close crosses back above the 61.8% retracement
   (`fib:r618`) from below. The pullback reached the golden pocket and turned
   back up through it, instead of the strategy trying to catch the fall at
   the level itself.
2. **Trend filter** — EMA(50) is above EMA(200), so the pullback is being
   bought inside an uptrend, not against a downtrend.
3. **Not stretched** — RSI(14) is below 60, so the reclaim is not already an
   overbought chase.
4. **Cooldown** — at least 240 bars have passed since the last position
   closed (`risk.cooldown`, after any close), so one pullback cannot be
   re-entered repeatedly while it chops around the level.

## Market and timeframe

- Instrument in the submitted document: `bx-market:v2/SIM/BTCUSDT`, 1-minute
  last-price bars, because that is what the repository's sample catalog
  generates and what the backtest below reproduces. Retargeting is one edit
  to `instruments[0].marketKey`; on a live venue I would run this on
  15-minute or higher bars, where a swing is a swing and fees are a smaller
  share of the move.
- Long only, one position at a time (`onlyWhenFlat`).

## Exit and risk rules

- **Stop**: half an ATR(14) below the 78.6% retracement (`fib:r786`). If the
  pullback goes that deep, the golden-pocket thesis is wrong.
- **Target**: the swing high the move retraced from (`swing:high`, wired to
  `protect:targetLevel`).
- **Time stop**: 120 bars. A reclaim that has not worked in two hours of
  1-minute bars is closed rather than left to drift.
- **Sizing**: `riskPercent` 0.25% of balance to the 78.6% level, capped at
  10% of balance notional (`maxPercentOfBalance`), because the entry-to-stop
  distance can be small and uncapped risk sizing would make the position
  mostly a fee-paying machine. That cap was added after a first run without
  it produced hundreds of positions and five figures of commissions on the
  same data.
- No trailing stop: the target is a fixed level, and trailing to breakeven
  on 1-minute noise stopped the trade out before the level was reached in
  early runs.

All of the above are document parameters (`swingStrength`, `emaFast`,
`emaSlow`, `rsiCap`, `stopAtr`, `riskPct`) and can be swept with
`parameterOverrides` in the backtest config.

## Reproduce the run

Engine commit `1aa9c57` (Release BYTEX Engine 1.0.1), .NET SDK 10.0.405.
The data is the repository's own generated sample catalog: synthetic
1-minute BTCUSDT bars, deterministic seed 7 in
`examples/Bytex.Examples/TestData.cs`, so no download or subscription is
needed and every reviewer generates byte-identical input.

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ZhangHaozhi001-fib-swing-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ZhangHaozhi001-fib-swing-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` in this directory is the exact configuration: SIM cash venue,
starting balances 1,000,000 USDT and 10 BTC, the 5,000-bar sample catalog,
default simulated fees and fills, no parameter overrides. The engine writes
`reports/fib-swing-reclaim/result.json`; the copy submitted here as
`result.json` is that file from my run.

## Result, and what it does not claim

Figures a reviewer can check in `result.json` (USDT):

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 bars |
| Orders / positions | 43 orders, 14 positions, all closed |
| Win rate | 35.7% (5 winners, 9 losers) |
| Ending balance | 997,027.02 USDT from 1,000,000.00 USDT |
| PnL | -2,972.98 USDT (-0.30%), all realized |
| Fees | 2,796.59 USDT |
| Max drawdown | 3,266.68 USDT (0.33%) |

This is a loss, and it should be: the sample catalog is a seeded random
walk, so there is no pullback structure in the data for the strategy to
exploit, and 1-minute bars make the simulated 0.1% commission the dominant
term. I am not claiming an edge from this run. What the submission shows is
a complete, valid, reproducible document — swing and Fibonacci levels, a
trend and RSI filter, level-anchored stop and target, cooldown and time
stop, capped risk sizing — that another developer can run, get the same
numbers, and then point at real archived data. Anyone evaluating the idea
itself should do exactly that before risking money on it.

One thing I found while building it: validating a document whose candle
series step (15 minutes) is not in the supplied catalog still reports
`valid (0 warnings)` with `--catalog`, and the backtest then evaluates zero
bars and reports zero orders with no warning. A coverage warning there
would have saved me a confused half hour.
