# Regression trend quality

**Market:** Binance Spot, BTCUSDT. **Timeframe:** 1-hour bars.
**Data:** real Binance public klines, 2023-01-01 to 2025-01-01 UTC, 17,543 bars.

A trend entry that asks two questions instead of one. Most trend rules ask
which way price went: a moving average crossed, a channel broke, a slope
turned up. This one also asks how cleanly it went there. It fits a
least-squares line through the last ten days of hourly closes and buys only
when the line is rising, the line explains most of the movement (R-squared
at or above `r2Min`), and price is holding above the fitted value. A rising
slope with a poor fit is mostly noise wearing a trend costume, and the
strategy refuses to pay commission for it.

## The idea

- **Entry.** The regression slope over `regPeriod` bars is positive, R-squared
  is at least `r2Min`, the close is above the fitted line, and the strategy is
  not cooling down after a losing trade. One position at a time.
- **Exit.** The slope turns negative or R-squared falls below `r2Exit`, which
  is the fit saying the trend it bought no longer exists. Underneath that sit
  an ATR stop at `atrMult` times ATR(14) below the fill, a target of
  `targetR` times the risk, and a time stop after `timeStopBars` bars.
- **Sizing.** A fixed `size` in the base asset (0.1 BTC by default), so the
  example stays readable. At the prices in this window that is roughly
  1,700 to 9,400 USDT of notional against a 100,000 USDT account, which is
  why the account-level percentages below are small. Swap the sizing block
  for `riskPercent` with `maxPercentOfBalance` to make it risk-based.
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
| `bars` | `data.bars` | the primary hourly series |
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
| `regPeriod` | 240 | bars in the regression window (ten days of hours) |
| `r2Min` | 0.55 | minimum R-squared to enter |
| `r2Exit` | 0.25 | R-squared below which the trade ends |
| `atrMult` | 2.5 | stop distance in ATR multiples |
| `targetR` | 2 | target in multiples of the risk |
| `timeStopBars` | 360 | take the position off after this many bars |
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-regression-trend-quality/strategy.json

# 2. download, verify and import the data (about 1 MB of archives)
./examples/community/andipangeranm142-regression-trend-quality/fetch-data.sh

# 3. optional: validate against the catalog as well
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/andipangeranm142-regression-trend-quality/strategy.json --catalog ./catalog-btcusdt-1h

# 4. run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest.json --output ./reports
```

The run writes `reports/regression-trend-quality-btcusdt-1h-2023-2024/`.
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
| Orders / positions | 193 orders, 64 closed positions, 0 open |
| Win rate | 40.6 % (26 winners, 38 losers) |
| Final balance | 100,768.92 USDT (+768.92, +0.77 %) |
| Fees paid | 643.48 USDT |
| Max drawdown | 1,542.11 USDT (1.53 %) |
| Sharpe / Sortino | 0.31 / 0.56 |
| Profit factor | 1.19 |
| Expectancy | 12.01 USDT per position |

A reviewer can check any of them in `result.json`: `totalOrders` is 193,
`totalPositions` is 64, and the `currencies[0]` block carries the balances,
commission total, drawdown, and ratios above.

For scale: buy and hold over the same bars went from 16,529.67 to
93,576.00, up 466 %, with a 32.3 % maximum drawdown on closes. This strategy
was in the market with a small fixed size and mostly flat, so it captured
almost none of that move. The comparison that matters is the control table
below, not the hold return.

## Controls

Same data, fees, and fill seed. Each row is the submitted configuration with
one change, set through `parameterOverrides`, except the year rows, which
restrict the catalog to that calendar year.

| Run | Change | Positions | Net (USDT) | Max DD | Profit factor |
| --- | ------ | --------- | ---------- | ------ | ------------- |
| **Submitted** | none | 64 | **+768.92** | 1.53 % | 1.19 |
| No fit gate | `r2Min: 0` | 189 | -114.14 | 1.57 % | 0.98 |
| Shorter window | `regPeriod: 120` | 86 | +343.14 | 1.99 % | 1.06 |
| Longer window | `regPeriod: 480` | 53 | +1,454.51 | 1.09 % | 1.41 |
| Stricter fit | `r2Min: 0.7` | 44 | -1,809.43 | 2.89 % | 0.52 |
| 2023 only | catalog restricted to 2023 | 31 | +589.08 | 0.33 % | 1.66 |
| 2024 only | catalog restricted to 2024 | 33 | +179.83 | 1.53 % | 1.06 |

The R-squared gate is the mechanism: without it the same slope rule trades
three times as often, pays 1,837.61 USDT of fees, and loses money. Both
calendar years end positive. A 480-bar window did better on this data and a
stricter fit did much worse; both are reported rather than adopted, because
picking them after seeing the window would be fitting to it.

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
| 2021-2022 | 45 | +1,442.82 | 403.73 | 1.23 % | 1.43 | -2,426.75 | -42.9 % |
| 2023-2024 (submitted) | 64 | +768.92 | 643.48 | 1.53 % | 1.19 | +4,196.01 | +466.1 % |
| 2025 | 25 | -2,047.85 | 557.78 | 2.47 % | 0.41 | -2,616.62 | -7.2 % |
| 2023-2024, double fees | 64 | +125.44 | 1,286.95 | 1.65 % | 1.03 | not run | +466.1 % |

Read plainly: the fit gate kept this long-only rule positive through the
2021-2022 fall while the EMA cross lost money there, and it still lost
2,047.85 USDT in 2025, a year that chopped sideways at high prices. On the
submitted window the plain EMA cross made far more, with a deeper drawdown
(2.07 % against 1.53 %) and 49 positions. Nothing here is a claim of an edge
that survives every regime. What the three windows together show is narrower
and checkable: the gate trades less often than the slope alone, stays
positive at double fees on the submitted window, and its worst year so far
is a sideways one, not a falling one.

Reproduce the extra rows from the repository root:

```sh
./examples/community/andipangeranm142-regression-trend-quality/fetch-data.sh 2021 2022
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest-2021-2022.json --output ./reports
./examples/community/andipangeranm142-regression-trend-quality/fetch-data.sh 2025
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest-2025.json --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest-benchmark-ema-cross.json --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/andipangeranm142-regression-trend-quality/backtest-double-fees.json --output ./reports
```

The EMA cross figures for 2021-2022 and 2025 come from the same benchmark
document and fee settings with only the catalog path and run id changed to
those windows; its 2025 run ends holding 0.1 BTC, so that net figure counts
the open position at the last close.

## Honest notes

- One instrument, three windows, 134 closed positions in total, and one of
  the three windows lost money. The profit factors above are not proof of
  an edge, and on the submitted window the fees are close to the net result.
  What the runs do prove is the mechanism: the fit gate cuts the trade count
  by two thirds against the slope alone and is the difference between a
  small profit and a loss after fees on real bars.
- Fills are optimistic in the usual backtest ways: bar execution with a
  seeded slippage model, no latency, no partial fills, no spread beyond the
  fee. A live run would do worse.
- The strategy is long-only. A short leg is the mirrored slope and price
  comparisons with a sell entry, and was left out so the risk rules stay
  legible on a spot instrument.

AI disclosure: I use AI tools, and I ran and verified everything above
myself.
