# Golden pocket rejection

Long-only retracement strategy as a version 2 strategy document (`strategy.json`).
It does not trade an indicator cross. It waits for price to retrace into the
61.8% Fibonacci level of the last confirmed swing — the "golden pocket" — and
then requires the bar itself to reject that level before entering.

## Idea

Most entries in this folder trigger on an oscillator or a moving-average
cross. This one triggers on a *level plus a rejection*:

1. `level.swing` (strength 5) tracks the last confirmed pivot high and low.
2. `level.fib` draws the retracement levels of that swing leg. Legs smaller
   than 0.2% are ignored (`minLegPct`): a pocket drawn on a noise swing is
   not a level anyone defends.
3. Price must be within 0.35% of the 61.8% level (`nearPct`) and close back
   above it.
4. The same bar must be a bullish pin bar (`cond.pattern.pinBar`, wick ratio
   at least 0.6, body at most 0.3) — a long lower wick is the rejection
   evidence, not just proximity to the level.
5. Two risk gates must also pass: a 60-bar cooldown after a losing close
   (`risk.cooldown`) and a 2%-of-balance daily loss cap (`risk.dailyLoss`).

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere).
- Input: 1-minute bars, evaluated at bar close.

## Entry, exit, sizing, risk rules

- **Entry:** market buy when all five conditions above hold on a bar close,
  only while flat (`onlyWhenFlat`), so at most one position at a time.
- **Sizing:** `riskPercent` 0.5% of balance risked to the stop, capped at
  10% of balance notional (`maxPercentOfBalance`).
- **Stop:** below the 78.6% level, offset by a further 0.25 ATR
  (`risk.exit`, anchor `level`). If the pocket fails, the next fib level is
  where the idea is wrong, so that is where the stop sits.
- **Target:** the 38.2% level. Entry at 61.8%, stop beyond 78.6%, target at
  38.2% gives roughly 1.4R of geometry before fees.
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** 240 bars (4 hours on 1-minute bars). A retracement bounce
  that has not worked in 4 hours is not the trade that was planned.
- **Loss gates:** 60-bar cooldown after a losing close; no new entries once
  the day's realised loss reaches 2% of balance.

## Backtest

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (main, 2026-12-24).
Data is the engine's generated sample catalog — synthetic, not market data —
so this run checks that the document executes and its risk rules bind; it is
not evidence the pocket holds on a real venue.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xkreyss-arch-golden-pocket-rejection/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xkreyss-arch-golden-pocket-rejection/backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT on the SIM cash venue, no parameter
overrides (document defaults), fees and fills as the simulated venue applies
them. The engine writes `reports/golden-pocket-rejection/result.json`; the
copy from the run below is submitted as `result.json` in this directory.

Result (checkable in `result.json`):

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-04T11:20Z (5,000 bars) |
| Orders / positions | 65 orders, 27 positions (27 closed, 0 open) |
| Win rate | 11.1% (3 winners, 24 losers) |
| Final balance | 99,683.77 USDT from 100,000.00 USDT |
| PnL | −316.23 USDT (−0.32%), fees 539.16 USDT |
| Max drawdown | 443.13 USDT (0.44%) |
| Profit factor / expectancy | 0.58 / −11.71 USDT |

## Honest read of the result

The strategy loses on this data, and the loss is mostly fees: 539.16 USDT of
fees against a 316.23 USDT net loss means the gross edge was positive but
far too small to pay taker fees at 1-minute frequency. The 61.8% pocket of a
5-bar swing on synthetic 1-minute bars is mostly noise, so the pin-bar
rejection fires often (27 trades in 3.5 days) and the stop beyond 78.6% is
close enough to be hit by ordinary wiggle. What did work as designed: every
exit came from the document's own stop/target/time-stop rules, drawdown
stayed bounded at 0.44% despite an 11% win rate, and the cooldown and daily
loss gates were part of the graph the engine executed. On a higher timeframe
with real data the same document would trade far less often; the parameters
(`swingStrength`, `minLegPct`, `nearPct`) are exposed for that, but I did not
tune them against this sample to manufacture a profit.

AI use: yes — an AI assistant (Muse) drafted the document and this README and
ran the build, validation and backtest on my machine; every number above is
from that actual run at the commit named.
