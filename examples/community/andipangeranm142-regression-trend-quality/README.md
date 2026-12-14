# Regression trend quality

A trend entry that asks two questions instead of one. Most trend rules ask
which way price went: a moving average crossed, a channel broke, a slope
turned up. This one also asks how cleanly it went there. It fits a
least-squares line through the last four hours of one-minute closes and buys
only when the line is rising, the line explains most of the movement
(R-squared at or above `r2Min`), and price is holding above the fitted value.
A rising slope with a poor fit is mostly noise wearing a trend costume, and
the strategy refuses to pay commission for it.

## The idea

- **Entry.** The regression slope over `regPeriod` bars is positive, R-squared
  is at least `r2Min`, the close is above the fitted line, and the strategy is
  not cooling down after a losing trade. One position at a time.
- **Exit.** The slope turns negative or R-squared falls below `r2Exit`, which
  is the fit saying the trend it bought no longer exists. Underneath that sit
  an ATR stop at `atrMult` times ATR(14) below the fill, a target of
  `targetR` times the risk, and a time stop after `timeStopBars` bars.
- **Sizing.** A fixed `size` in the base asset (0.1 BTC by default), so the
  example stays readable. Swap the sizing block for `riskPercent` with
  `maxPercentOfBalance` to make it risk-based.
- **Risk rules.** `onlyWhenFlat` on the entry, the stop and target live at the
  venue through `risk.exit`, and `risk.cooldown` blocks new entries for
  `cooldownBars` bars after a loss, so a broken trend is not bought again on
  the next bar.

The exit is the part worth reading. A slope-only rule holds until the slope
itself flips, which is late. The R-squared exit leaves earlier, when the
movement stops being a line at all, and the gap between `r2Min` and `r2Exit`
keeps the strategy from flickering in and out around one threshold.

## The document

`strategy.json` is an engine strategy document (schema 2.0), so the same file
runs in backtest, sandbox, and live. The graph is:

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
| `reg` | `ind.linreg` (period `regPeriod`) | fitted value, slope, and R-squared |
| `slopeUp` | `cond.compare` (slope > 0) | the trend points up |
| `fitOk` | `cond.compare` (R-squared >= `r2Min`) | the trend is clean |
| `aboveLine` | `cond.compare` (close > fitted value) | price confirms the line |
| `entryOk` | `cond.all` | slope, fit, price, and cooldown together |
| `cooldown` | `risk.cooldown` | no re-entry after a loss |
| `buy` | `act.order` (market, buy) | entry sized by `size`, only when flat |
| `slopeDown` | `cond.compare` (slope < 0) | the trend turned |
| `fitLost` | `cond.compare` (R-squared < `r2Exit`) | the trend dissolved |
| `trendOver` | `cond.any` | either exit signal |
| `exit` | `act.close` | leave the position |
| `atr` | `ind.atr` (14) | stop distance |
| `protect` | `risk.exit` | ATR stop, `targetR` target, time stop |

## Parameters

| Name | Default | Meaning |
| ---- | ------- | ------- |
| `regPeriod` | 240 | bars in the regression window (four hours of minutes) |
| `r2Min` | 0.55 | minimum R-squared to enter |
| `r2Exit` | 0.25 | R-squared below which the trade ends |
| `atrMult` | 2.5 | stop distance in ATR multiples |
| `targetR` | 2 | target in multiples of the risk |
| `timeStopBars` | 360 | take the position off after this many bars |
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
   the same generator the repository quick start uses, with the default seed,
   so the bars are identical on every machine.

2. Check the document the way CI does:

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-regression-trend-quality/strategy.json
   ```

   This prints `Regression trend quality: valid (0 warnings)`.

3. Run the backtest:

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest.json --output ./reports
   ```

   The run writes `reports/regression-trend-quality-sample/`. `result.json`
   in this directory is that file, copied unchanged.

## What the run produced

Configuration: `SIM` cash account, `1 000 000 USDT` and `10 BTC` to start,
maker and taker 10 bp on the simulated spot instrument,
`barExecution: ohlcPath`.

| Figure | Value |
| ------ | ----- |
| Bars processed | 5 000 (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`) |
| Orders / positions | 81 orders, 27 closed positions, 0 open |
| Win rate | 55.6 % (15 winners, 12 losers) |
| Net P&L (USDT) | +72.871557 USDT, including 291.517443 USDT of commissions |
| Max drawdown | 111.757091 USDT (0.0112 %) |
| Sharpe / Sortino | 6.815 / 21.845 |
| Profit factor | 1.1985 |

A reviewer can check any of them in `result.json`: `totalOrders` is 81,
`totalPositions` is 27, and the `currencies[0]` block carries the balances,
commission total, drawdown, and ratios above. `runStarted`, `runFinished`,
and `elapsedSeconds` differ on every run. Every figure in the table is
reproducible, because the data is generated and the engine is deterministic.
Running step 3 twice gives byte-identical `orders.csv`, `fills.csv`, and
`positions.csv`, which I verified with checksums.

## Honest notes

- The bundled catalog is a seeded random walk with no exploitable structure,
  so a profit factor of 1.20 over 27 trades is what luck looks like, not an
  edge. The commissions are four times the net result. What the run proves is
  that the mechanism enters only on a clean rising fit, leaves when the fit
  or the slope dies, and never holds more than one position. Run it on real
  bars before reading anything into the sign of the result.
- The window matters more than the thresholds on this sample. At
  `regPeriod` 60 the same document overtrades (38 positions, profit factor
  0.65), at 120 it is near break-even after fees (25 positions, 0.93), and
  at 360 it stays positive with fewer trades (23 positions, 46.93 USDT net).
  I picked 240 because a four-hour trend window matches how the exit rules
  are timed, and I am reporting the neighbours so the choice is not mistaken
  for a tuned optimum.
- Raising `r2Min` to 0.7 made the sample worse, not better (18 positions,
  profit factor 0.59). On a random walk a stricter fit mostly selects the
  stretches that are about to revert. Whether that holds on real trending
  data is exactly what a reviewer with a real catalog can check.
- The strategy is long-only. A short leg is the mirrored slope and price
  comparisons with a sell entry, and was left out so the risk rules stay
  legible on a spot instrument.

AI disclosure: I use AI tools, and I ran and verified everything above
myself.
