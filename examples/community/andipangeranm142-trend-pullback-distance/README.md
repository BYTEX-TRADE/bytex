# Trend pullback by distance

**Market:** Binance Spot, BTCUSDT. **Timeframe:** 1-hour bars.
**Data:** real Binance public klines, 2023-01-01 to 2025-01-01 UTC, 17,543 bars.

A pullback entry defined by distance, not by an oscillator level. Most
pullback rules wait for RSI or a similar gauge to dip and recover, which
says nothing about how far price actually fell. This strategy measures the
fall itself: the percent distance from the close to a fast Hull average,
inside a slow uptrend. Too close to the average and there is no discount
worth paying commission for. Too far below it and the move is no longer a
pullback, it is the trend breaking. The band between those two distances is
the entry, and a Chande momentum reading back above a shallow floor
confirms the fall has stopped before the order goes in.

## The idea

- **Trend.** A slow Hull average over `slowPeriod` bars must be rising,
  measured by its percent slope over `slopeLookback` bars. No rising slow
  trend, no trade, however cheap the pullback looks.
- **Entry.** The close sits between `pullbackFar` and `pullbackNear`
  percent below a fast Hull average over `fastPeriod` bars, CMO over
  `cmoPeriod` bars is at or above `cmoFloor`, and the strategy is not
  cooling down after a loss. One position at a time.
- **Exit.** Price stretches `stretchExit` percent above the fast average,
  or the slow trend slope turns down. Underneath those sit an ATR stop at
  `atrMult` times ATR(14) below the fill, a target of `targetR` times the
  risk, and a time stop after `timeStopBars` bars. The target is wide on
  purpose: a pullback entry that only aims at the average gives back most
  of its winners to commission, so the trade is allowed to run past it.
- **Sizing.** A fixed `size` in the base asset (0.1 BTC by default), so the
  example stays readable. At the prices in this window that is roughly
  1,700 to 9,400 USDT of notional against a 100,000 USDT account, which is
  why the account-level percentages below are small. Swap the sizing block
  for `riskPercent` with `maxPercentOfBalance` to make it risk-based.
- **Risk rules.** `onlyWhenFlat` on the entry, the stop and target live at
  the venue through `risk.exit`, and `risk.cooldown` blocks new entries for
  `cooldownBars` bars after a loss, so a broken pullback is not bought
  again on the next bar.

## The document

`strategy.json` is an engine strategy document, so the same file runs in
backtest, sandbox, and live. The graph is:

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary hourly series |
| `slow` | `ind.hma` (period `slowPeriod`) | the slow trend line |
| `slowSlope` | `ind.slope` (percent, `slopeLookback`) | whether the slow trend rises |
| `fast` | `ind.hma` (period `fastPeriod`) | the average price pulls back from |
| `dist` | `ind.distance` (percent) | close versus fast average, in percent |
| `cmo` | `ind.cmo` (period `cmoPeriod`) | share of recent movement that went up |
| `trendUp` | `cond.compare` (slope > 0) | slow trend rising |
| `deepEnough` | `cond.compare` (distance <= `pullbackNear`) | a real discount exists |
| `notBroken` | `cond.compare` (distance >= `pullbackFar`) | not so deep it is a break |
| `fallStopped` | `cond.compare` (CMO >= `cmoFloor`) | the fall has stopped |
| `entryOk`, `entryCore` | `cond.all` | every entry condition together |
| `cooldown` | `risk.cooldown` | no re-entry after a loss |
| `buy` | `act.order` (market, buy) | entry sized by `size`, only when flat |
| `stretched` | `cond.compare` (distance >= `stretchExit`) | price ran too far above |
| `trendDown` | `cond.compare` (slope < 0) | the slow trend turned |
| `trendOver` | `cond.any` | either exit signal |
| `exit` | `act.close` | leave the position |
| `atr` | `ind.atr` (14) | stop distance |
| `protect` | `risk.exit` | ATR stop, `targetR` target, time stop |

## Parameters

| Name | Default | Meaning |
| ---- | ------- | ------- |
| `slowPeriod` | 240 | bars in the slow Hull average (ten days of hours) |
| `slopeLookback` | 60 | bars over which the slow slope is measured |
| `fastPeriod` | 60 | bars in the fast Hull average (two and a half days) |
| `pullbackNear` | -0.05 | closest entry, percent below the fast average |
| `pullbackFar` | -0.4 | deepest entry, percent below the fast average |
| `cmoPeriod` | 14 | bars in the Chande momentum window |
| `cmoFloor` | -10 | CMO level that says the fall has stopped |
| `stretchExit` | 0.8 | percent above the fast average that ends the trade |
| `atrMult` | 2.5 | stop distance in ATR multiples |
| `targetR` | 4 | target in multiples of the risk |
| `timeStopBars` | 720 | take the position off after this many bars |
| `cooldownBars` | 30 | no entry for this many bars after a loss |
| `size` | 0.1 | fixed trade size in BTC |

The defaults are round numbers chosen before this window was run. They were
not searched against it, and the controls below report the neighbours that
did better as well as the ones that did worse.

## Data

`fetch-data.sh` downloads the 24 monthly BTCUSDT 1h archives for 2023 and
2024 from `data.binance.vision`, verifies each one against the SHA-256
Binance publishes beside it, and restamps every bar on its close time,
because Binance stamps a bar with its open time and the engine stamps time
bars on their close. The normalised `bars.csv` has 17,543 bars stamped
2023-01-01 01:00 to 2025-01-01 00:00 UTC (Binance's archive is missing one
hour), and its SHA-256 is
`32c08c23ae3ddf268505c5838e085f257eb5db067931edc1cb9fb222e27d6bd9`.
The script writes the BTCUSDT instrument definition itself (tick 0.01, lot
0.00001, maker and taker fee 0.001) and imports the bars into
`./catalog-btcusdt-1h`. The data itself is not committed.

## Reproduce the run

Engine source at commit `a0e400c3438e29dd0839bca6b081491c097606b2`, the
`main` this was written against. Run everything from the repository root.

```sh
# 1. validate the document (the same check CI runs)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-trend-pullback-distance/strategy.json

# 2. download, verify and import the data (about 1 MB of archives)
./examples/community/andipangeranm142-trend-pullback-distance/fetch-data.sh

# 3. optional: validate against the catalog as well
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-trend-pullback-distance/strategy.json --catalog ./catalog-btcusdt-1h

# 4. run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest.json --output ./reports
```

The run writes `reports/trend-pullback-distance-btcusdt-1h-2023-2024/`.
`result.json` in this directory is that file, copied unchanged. I ran the
same configuration twice and `orders.csv`, `fills.csv`, and `positions.csv`
were byte-identical between the runs, verified with checksums. Only the
wall-clock fields `runStarted`, `runFinished`, and `elapsedSeconds` differ.

Backtest assumptions, from `backtest.json`: 100,000 USDT starting balance,
spot cash account, netting, custom fees 0.10% maker and 0.10% taker (Binance
spot base tier, no BNB discount), `barExecution: ohlcPath`,
`probSlippage: 0.5`, `fillModelSeed: 42`, document defaults with no
parameter overrides.

## What the run produced

All money figures are USDT, net of fees, from `result.json`
(`currencies[0]`).

| Figure | Value |
| ------ | ----- |
| Bars processed | 17,543 hourly bars, 2023-01-01 to 2025-01-01 UTC |
| Orders / positions | 606 orders, 169 closed positions, 0 open |
| Win rate | 49.7 % (84 winners, 85 losers) |
| Final balance | 100,195.29 USDT (+195.29, +0.20 %) |
| Fees paid | 1,725.22 USDT |
| Max drawdown | 1,302.55 USDT (1.29 %) |
| Sharpe / Sortino | 0.10 / 0.14 |
| Profit factor | 1.03 |
| Expectancy | 1.16 USDT per position |

A reviewer can check any of them in `result.json`: `totalOrders` is 606,
`totalPositions` is 169, and the `currencies[0]` block carries the balances,
commission total, drawdown, and ratios above.

Read that table plainly: on real hourly bars this entry barely clears its
own fees. The fees are close to nine times the net result. The value of the
example is the measured-distance mechanism and the controls below, which
show each part of the entry earning its place, not a claim that the default
parameters make money.

For scale: buy and hold over the same bars went from 16,529.67 to
93,576.00, up 466 %, with a 32.3 % maximum drawdown on closes. This strategy
traded a small fixed size and was flat most of the time, so it captured
almost none of that move.

## Controls

Same data, fees, and fill seed. Each row is the submitted configuration with
one change, set through `parameterOverrides`, except the year rows, which
restrict the catalog to that calendar year.

| Run | Change | Positions | Net (USDT) | Max DD | Profit factor |
| --- | ------ | --------- | ---------- | ------ | ------------- |
| **Submitted** | none | 169 | **+195.29** | 1.29 % | 1.03 |
| No CMO floor | `cmoFloor: -100` | 189 | -211.93 | 1.56 % | 0.97 |
| No distance band | `pullbackNear: 0`, `pullbackFar: -5` | 194 | -265.33 | 1.65 % | 0.97 |
| Longer cooldown | `cooldownBars: 72` | 141 | +491.29 | 1.21 % | 1.09 |
| Faster average | `fastPeriod: 30` | 204 | -381.84 | 1.30 % | 0.96 |
| Slower trend | `slowPeriod: 480` | 163 | -688.76 | 2.10 % | 0.90 |
| 2023 only | catalog restricted to 2023 | 75 | -176.62 | 0.45 % | 0.90 |
| 2024 only | catalog restricted to 2024 | 92 | +235.51 | 1.29 % | 1.05 |

Removing either the CMO floor or the distance band turns the result
negative, so both parts of the entry are doing work. A longer cooldown did
better on this data and is reported rather than adopted, because picking it
after seeing the window would be fitting to it. 2023 lost money and 2024
made it back; there is no year here that proves an edge.

## Out-of-sample years, benchmark, and cost stress

The defaults above were fixed before the 2023-2024 window was run. The same
document, with no parameter change, was then run on two windows it had not
been shaped by: 2021-2022, a falling market, and 2025. Each window is built
by the same script with the years named, and every archive is checked against
the SHA-256 Binance publishes beside it. The normalised bar files hash to
`101de2e9f872228af38e30040c6d5200a0092fecbac9e9fbba0829b7801dd4f7`
(17,507 bars, 2021-2022) and
`37fd1f72162ef8abf41e50d30fffd7a9fed5571745ab946ec81a98b500d14398`
(8,760 bars, 2025). Binance stamps the 2025 archives in microseconds where
the older ones use milliseconds; the script scales those down before
restamping, which is why the 2025 bar count is a clean 8,760.

Two comparisons run beside it. `benchmark-ema-cross.json` is a plain 50/200
EMA cross on the same hourly bars at the same fixed 0.1 BTC size, same fees
and fill seed, runnable from `backtest-benchmark-ema-cross.json`. The price
change column is the first to last close of each window, the buy and hold
scale. The cost stress row reruns the submitted window at double fees,
0.20% a side, from `backtest-double-fees.json`.

| Window | Positions | Net (USDT) | Fees | Max DD | Profit factor | EMA cross net | Price change |
| ------ | --------- | ---------- | ---- | ------ | ------------- | ------------- | ------------ |
| 2021-2022 | 185 | -4,087.57 | 1,488.68 | 4.12 % | 0.56 | -2,426.75 | -42.9 % |
| 2023-2024 (submitted) | 169 | +195.29 | 1,725.22 | 1.29 % | 1.03 | +4,196.01 | +466.1 % |
| 2025 | 83 | -2,508.16 | 1,699.48 | 2.82 % | 0.65 | -2,616.62 | -7.2 % |
| 2023-2024, double fees | 169 | -1,529.93 | 3,450.44 | 1.95 % | 0.79 | not run | +466.1 % |

Read plainly: outside the submitted window this entry loses money in both
directions of market, and at double fees it loses money inside it too. The
plain EMA cross beat it on the submitted window by a wide margin and lost
less in the falling one. The controls above still show the band and the CMO
floor each improving the submitted window, so the mechanism does what the
idea says; the out-of-sample rows show that is not enough, at this size and
trade rate, to clear real fees in a market that is not rising. The defaults
are left as submitted rather than refitted to these windows, because picking
new ones after seeing them would turn them into training data. Anyone
building on this example should start from the fee problem: fewer, larger
trades, or a maker entry, measured on data the new rule has not seen.

Reproduce the extra rows from the repository root:

```sh
./examples/community/andipangeranm142-trend-pullback-distance/fetch-data.sh 2021 2022
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest-2021-2022.json --output ./reports
./examples/community/andipangeranm142-trend-pullback-distance/fetch-data.sh 2025
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest-2025.json --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest-benchmark-ema-cross.json --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest-double-fees.json --output ./reports
```

The EMA cross figures for 2021-2022 and 2025 come from the same benchmark
document and fee settings with only the catalog path and run id changed to
those windows; its 2025 run ends holding 0.1 BTC, so that net figure counts
the open position at the last close.

## Honest notes

- One instrument, three windows, 437 closed positions in total, and only
  the submitted window ends positive. Treat the sign as unproven. What is
  proven is narrower: the band and the floor each change the outcome in the
  direction the idea predicts on the submitted window, and the fee load is
  what the other two windows cannot carry.
- The entry trades often for its size. 169 round trips at 0.10% a side is
  where most of the gross result went, and any live version needs the
  cooldown and band retuned on data it has not seen, or a maker entry.
- Fills are optimistic in the usual backtest ways: bar execution with a
  seeded slippage model, no latency, no partial fills, no spread beyond the
  fee. A live run would do worse, and this one has little room to do worse.
- The strategy is long-only. A short leg is the mirrored slope and distance
  comparisons with a sell entry, and was left out so the risk rules stay
  legible on a spot instrument.

AI disclosure: I use AI tools, and I ran and verified everything above
myself.
