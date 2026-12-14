# Trend pullback by distance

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
  example stays readable. Swap the sizing block for `riskPercent` with
  `maxPercentOfBalance` to make it risk-based.
- **Risk rules.** `onlyWhenFlat` on the entry, the stop and target live at
  the venue through `risk.exit`, and `risk.cooldown` blocks new entries for
  `cooldownBars` bars after a loss, so a broken pullback is not bought
  again on the next bar.

## The document

`strategy.json` is an engine strategy document, so the same file runs in
backtest, sandbox, and live. The graph is:

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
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
| `slowPeriod` | 240 | bars in the slow Hull average (four hours of minutes) |
| `slopeLookback` | 60 | bars over which the slow slope is measured |
| `fastPeriod` | 60 | bars in the fast Hull average (one hour of minutes) |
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

## Reproduce the run

Engine source at commit `a0e400c3438e29dd0839bca6b081491c097606b2`, the
`main` this was written against. Run everything from the repository root.

1. Build and generate the sample catalog (deterministic: seed 7, 5000
   one-minute bars from 2025-01-01T00:01:00Z, starting price 50 000):

   ```sh
   dotnet build
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```

   `write-sample-catalog` writes `bx-market:v2/SIM/BTCUSDT` and 5000 bars of
   `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` into `./catalog`. It is
   the same generator the repository quick start uses, with the default
   seed, so the bars are identical on every machine.

2. Check the document the way CI does:

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-trend-pullback-distance/strategy.json
   ```

   This prints `Trend pullback by distance: valid (0 warnings)`.

3. Run the backtest:

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-trend-pullback-distance/backtest.json --output ./reports
   ```

   The run writes `reports/trend-pullback-distance-sample/`. `result.json`
   in this directory is that file, copied unchanged.

## What the run produced

Configuration: `SIM` cash account, `1 000 000 USDT` and `10 BTC` to start,
maker and taker 10 bp on the simulated spot instrument,
`barExecution: ohlcPath`.

| Figure | Value |
| ------ | ----- |
| Bars processed | 5 000 (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`) |
| Orders / positions | 78 orders, 23 closed positions, 0 open |
| Win rate | 47.8 % (11 winners, 12 losers) |
| Net P&L (USDT) | +174.563705 USDT, including 245.993295 USDT of commissions |
| Max drawdown | 117.364575 USDT (0.0117 %) |
| Sharpe / Sortino | 8.474 / 43.200 |
| Profit factor | 1.602 |

A reviewer can check any of them in `result.json`: `totalOrders` is 78,
`totalPositions` is 23, and the `currencies[0]` block carries the balances,
commission total, drawdown, and ratios above. `runStarted`, `runFinished`,
and `elapsedSeconds` differ on every run. Every figure in the table is
reproducible, because the data is generated and the engine is
deterministic. Running step 3 twice gives byte-identical `orders.csv`,
`fills.csv`, and `positions.csv`, which I verified with checksums.

## Honest notes

- The bundled catalog is a seeded random walk with no exploitable
  structure, so a profit factor of 1.60 over 23 trades is what luck looks
  like, not an edge. The commissions are larger than the net result. What
  the run proves is that the mechanism only buys inside the distance band
  while the slow trend rises, leaves on the stretch, trend, stop, target,
  or time rules, and never holds more than one position. Run it on real
  bars before reading anything into the sign of the result.
- Two earlier shapes of this idea failed on the same sample and are worth
  knowing about. With a nearer stretch exit and a 2R target the same entry
  overtraded and lost (46 positions, profit factor 0.38), because winners
  were cut at the average while commission was paid on every round trip.
  The wide target and long time stop are what changed that, which is a
  statement about trade management on this sample, not about the entry
  signal being right.
- Sensitivity around the defaults, same sample, one parameter at a time:
  `targetR` 3 gives 25 positions and profit factor 1.36, `targetR` 5 gives
  21 positions and 1.37. `slowPeriod` 120 is near break-even after fees
  (31 positions, 0.95) and 360 is stronger (20 positions, 2.35).
  `fastPeriod` 30 gives 22 positions and 2.14, 120 gives 22 positions and
  1.43. Raising `cmoFloor` to 10 nearly removes the result (22 positions,
  1.03), so the shallow floor matters: waiting for momentum to look strong
  again means buying after the discount is gone. The stretch exit never
  bound on this sample, since 0.6 and 1.0 produce identical runs; the
  target, stop, and trend exits did the work. I am reporting the neighbours
  so the defaults are not mistaken for a tuned optimum.
- The strategy is long-only. A short leg is the mirrored slope and distance
  comparisons with a sell entry, and was left out so the risk rules stay
  legible on a spot instrument.

AI disclosure: I use AI tools, and I ran and verified everything above
myself.
