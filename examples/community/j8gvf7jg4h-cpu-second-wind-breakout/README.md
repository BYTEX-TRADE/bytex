# Second Wind Breakout

A long-only trend-continuation strategy for Bytex, written as a JSON strategy document (schema 2.0). It treats the
first breakout above the 20-bar range as a probe and buys only a second breakout close that arrives before a confirmed
swing low prints — the first break is the test, the second break is the wind behind it.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`. Retarget the single `instruments` entry to run the document on another
  market.
- Input: 1-minute bars (`main` candle series), evaluated at each bar close. No tick or quote evaluation.
- Direction: long only, one position at a time.
- Built-in nodes only: `data.bars`, `ind.ema`, `ind.slope`, `ind.atr`, `ind.adx`, `level.range`, `level.swing`,
  `cond.cross`, `cond.compare`, `cond.all`, `flow.counter`, `flow.gate`, `risk.dailyLoss`, `risk.cooldown`,
  `act.order`, `risk.exit`.

## The idea

A close above the recent range high is a weak signal on its own: the first push out of a range is often the one that
fails and lets the range reform. This document asks for a second push before it buys:

- A **breakout close** is a close that crosses above the highest high of the 20 completed bars before it
  (`level.range`, `excludeCurrent: true`; default `rangeLookback` 20).
- A **confirmed swing low** is a local low lower than the three bars on either side, confirmed three bars after it
  forms (`level.swing`, strength 3).
- A counter (`flow.counter`, `attempt` 2) counts breakout closes and is reset to zero by every confirmed swing low
  (`swing:newLow` — a pulse). A breakout close is traded only while the counter has reached its target: the first
  breakout since the last swing low is the probe and is skipped.

The document is in a "Waiting for the second wind" phase while flat and moves to "In position" when the entry order
fills; it returns to the first phase when the protected position closes (`protect:closed`).

## Entry conditions (all on the same bar close)

Trend gate:

1. The close is above the 200-bar EMA (`trendPeriod` 200).
2. That EMA is rising: its 20-bar percent slope (`ind.slope`, `percent: true`) is above zero.
3. ADX(14) is at or above 20 (`adxMin`) and +DI is above −DI.

Trigger and guards:

4. A traded breakout close (the second or later since the last confirmed swing low).
5. No position is open (`onlyWhenFlat: true`).
6. The UTC day's realised loss is under 2% of balance (`risk.dailyLoss`, `unit: percentOfBalance`, `dailyLossPct` 2).
7. At least 30 bars have passed since a losing position closed (`risk.cooldown`, `cooldownBars` 30, losers only).

## Position sizing, stop and exits

- **Sizing** (`act.order`): `riskPercent` 0.5% of balance against the entry-to-stop distance, with a ceiling of 25% of
  balance (`maxPercentOfBalance`, `maxPct` 25). On this dataset the stop sits 0.20–0.48% of price below the entry
  (median 0.33%), so the 25% ceiling is what binds on every entry: a typical position is about 27,000 USDT of notional
  and risks about 88 USDT (0.08% of balance) at its stop. The `riskPct` figure only binds when the stop is further
  than 2% away.
- **Stop**: the midpoint of the broken 20-bar range (`range:mid` → `protect:stopLevel`), placed with the position as a
  reduce-only stop-market order (`risk.exit`, `stop.anchor: level`, zero offset). The idea is wrong when price falls
  back into the lower half of the range it broke out of.
- **Target**: 4R — four times the entry-to-stop distance — as a reduce-only limit order (`target.unit: r`,
  `targetR` 4).
- **Time stop**: 480 bars (8 hours); the position is closed whatever it is doing (`timeStopBars` 480).
- **No trailing stop and no partial exit.** Both were tested and left out on purpose (see the second table below):
  taking half off at 1R and moving the stop to breakeven turned the same entries into a losing run.

## Reproduce the reported run

Engine commit `a0e400c` ("Hackathon (#2)"), `bytex 0.11.0`, .NET SDK 10.0.405, Linux x64.

The reported run uses the repository's own deterministic synthetic catalog (`write-sample-catalog`), so anyone can
reproduce it byte for byte without a data subscription. It is a mechanics and risk-behaviour demonstration, **not**
evidence that the strategy makes money in a real market: the generator is a seeded random walk with a strong upward
drift (price rises from 50,000 to about 425,000 over the window), and a long-only trend rule is expected to look
flattered on it.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 60000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/j8gvf7jg4h-cpu-second-wind-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/j8gvf7jg4h-cpu-second-wind-breakout/backtest.json --output ./reports
```

The backtest writes `reports/second-wind-breakout/result.json`. Rerunning it produced an identical `result.json`
apart from `runStarted`, `runFinished` and `elapsedSeconds`.

### Input dataset

- Generator: `examples/Bytex.Examples` command `write-sample-catalog ./catalog 60000`
  (`TestData.RandomWalkBars`), seed 7, 60,000 one-minute bars, start price 50,000 USDT.
- First bar stamped 2025-01-01T00:01Z, last bar 2025-02-11T16:00Z.
- Each bar draws from `System.Random(7)`: `drift = (nextDouble() - 0.48) × price × 0.002`, `close = open + drift`
  (floored at 1), high and low wicks up to 0.1% of price either side, volume `1 + nextDouble() × 10`.
- Instrument `bx-market:v2/SIM/BTCUSDT`: spot, price precision 2, size precision 6, maker fee 0.1%, taker fee 0.1%.
- Backtest configuration (`backtest.json`): SIM venue, cash account, starting balances 100,000 USDT and 0 BTC;
  data `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` read from `./catalog`; `parameterOverrides: {}` — the
  submitted values are the document's defaults; output directory `./reports`.
- The simulator models book depth and partial fills (`simulation: ["bookDepth", "partialFills"]`): each fill is
  bounded by the volume the bar offers (10% of bar volume). 45 fills in this run were bounded this way.

### Reported figures (check these in `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-02-11T16:00Z, 60,000 bars |
| Orders / fills | 627 orders, 454 fills |
| Positions | 205 (204 closed, 1 open at the end) |
| Win rate | 47.5% (97 winners, 107 losers) |
| Final account value | **114,051.89 USDT** (last point of `equityCurves.USDT`; start 100,000 USDT) |
| Total PnL | **+14,051.89 USDT (+14.05%)** — realised +13,863.23, unrealised +188.66 |
| Commissions | 10,984.01 USDT (gross before fees +25,035.90; fees take 78% of the net) |
| Max drawdown | **1,061.44 USDT (0.95%)** |
| Sharpe / Sortino | 11.48 / 31.51 |
| Profit factor / expectancy | 1.96 / +68.10 USDT per trade |
| Average winner / loser | +292.31 / −135.16 USDT |
| Largest winner / loser | +462.32 / −228.40 USDT |
| Average holding time | 2 h 14 m |
| Exits | 98 at the stop, 90 at the 4R target, 12 at the 8-hour time stop, 4 split between target and stop within one bar |

All money figures are in USDT, the account's quote currency. `result.json` reports `currencies[USDT].endingBalance`
as 85,390.36 because that figure is the USDT cash balance while 0.067026 BTC is still held at the end; the account
value is the last point of `equityCurves.USDT` (114,051.89), which equals the starting balance plus `totalPnl`.

## Parameter sensitivity (one at a time)

One parameter changed from the submitted defaults at a time, same catalog and config, through `parameterOverrides`.
The submitted defaults were **not** moved to the best row: a 5R target would have scored better on this sample, but
that is fitting the seed rather than the market. (`swingStrength` is a node parameter, not a document parameter, so
its two rows were produced by editing that node value.)

| Variant | Return | Max DD | Sharpe | PF | Closed | Win rate | Commissions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Submitted defaults** | **+14.05%** | **0.95%** | **11.48** | **1.96** | **204** | **47.5%** | **10,984.01** |
| attempt 1 (no confirmation) | +12.77% | 1.08% | 10.58 | 1.65 | 279 | 45.2% | 14,867.30 |
| attempt 3 | +7.24% | 0.87% | 10.66 | 2.19 | 88 | 50.0% | 4,612.40 |
| rangeLookback 10 | +5.62% | 1.27% | 5.94 | 1.37 | 238 | 41.6% | 12,219.00 |
| rangeLookback 15 | +8.88% | 0.91% | 8.62 | 1.59 | 218 | 43.6% | 11,361.20 |
| rangeLookback 30 | +18.79% | 0.68% | 18.29 | 2.66 | 165 | 53.9% | 9,001.90 |
| rangeLookback 40 | +20.49% | 0.98% | 17.36 | 2.94 | 148 | 55.4% | 8,145.80 |
| trendPeriod 100 | +12.34% | 1.08% | 11.12 | 1.82 | 206 | 46.1% | 10,976.10 |
| trendPeriod 300 | +13.73% | 0.95% | 11.14 | 1.91 | 208 | 47.1% | 11,186.30 |
| adxMin 0 | +16.55% | 0.83% | 12.78 | 2.08 | 218 | 49.1% | 11,893.40 |
| adxMin 15 | +16.60% | 0.83% | 13.03 | 2.11 | 214 | 49.5% | 11,671.30 |
| adxMin 25 | +13.97% | 0.86% | 11.98 | 2.19 | 168 | 48.8% | 9,025.80 |
| adxMin 30 | +10.66% | 1.50% | 10.72 | 2.22 | 125 | 49.6% | 6,696.70 |
| targetR 2 | +0.48% | 1.52% | 0.65 | 1.02 | 253 | 51.4% | 12,775.90 |
| targetR 3 | +9.49% | 1.26% | 9.08 | 1.69 | 216 | 51.4% | 11,421.50 |
| targetR 5 | +20.60% | 1.31% | 17.13 | 2.72 | 171 | 50.3% | 9,513.70 |
| targetR 6 | +20.04% | 1.74% | 15.21 | 2.74 | 158 | 46.2% | 8,778.50 |
| targetR 8 | +19.16% | 1.64% | 13.45 | 2.50 | 153 | 42.5% | 8,422.60 |
| timeStopBars 240 | +9.01% | 0.95% | 10.76 | 1.60 | 214 | 46.3% | 11,277.30 |
| timeStopBars 960 | +13.73% | 0.95% | 10.54 | 1.97 | 199 | 46.7% | 10,676.40 |
| timeStopBars 0 (no time stop) | +13.80% | 0.95% | 10.60 | 2.00 | 197 | 47.2% | 10,579.60 |
| cooldownBars 1 | +13.81% | 0.95% | 11.28 | 1.92 | 206 | 47.1% | 11,089.20 |
| cooldownBars 120 | +13.28% | 1.18% | 9.91 | 2.10 | 174 | 49.4% | 9,344.80 |
| dailyLossPct 1 | +14.05% | 0.95% | 11.48 | 1.96 | 204 | 47.5% | 10,984.00 |
| dailyLossPct 5 | +14.05% | 0.95% | 11.48 | 1.96 | 204 | 47.5% | 10,984.00 |
| maxPct 10 | +5.31% | 0.38% | 12.31 | 1.89 | 208 | 46.6% | 4,288.40 |
| maxPct 50 | +32.70% | 1.51% | 13.64 | 2.25 | 187 | 52.4% | 22,057.90 |
| swingStrength 2 | +14.74% | 0.81% | 13.48 | 2.29 | 173 | 51.4% | 9,305.00 |
| swingStrength 5 | +15.01% | 0.80% | 14.84 | 1.95 | 217 | 47.5% | 11,768.20 |

Reading the table:

- The confirmation rule is the part that pays for itself: removing it (attempt 1) adds 75 trades and 3,883 USDT of
  commissions while returning less. Requiring a third breakout (attempt 3) trades far less and earns less.
- The daily loss limit never bound on this sample (both tested levels produced the identical run), and the loss
  cooldown moved the result by about one percentage point; both stay in as guards.
- Position size moves the result almost proportionally (maxPct 10 → +5.31%, maxPct 50 → +32.70%), with drawdown
  rising more slowly than return. The submitted 25% ceiling is a deliberate middle.
- A 2R target barely clears the fee bill (+0.48%); 3R and beyond is where the trend pays.

## Design variants that were tried and left out

| Variant | Return | Max DD | Closed | Win rate | Commissions |
| --- | ---: | ---: | ---: | ---: | ---: |
| Partial 50% at 1R, stop to breakeven (4R target) | −2.27% | 3.52% | 219 | 51.6% | 10,920.40 |
| Stop to breakeven after 3R (4R target) | +13.43% | 0.95% | 205 | 46.8% | 11,016.80 |
| Trailing stop 3×ATR after 2R (8R target) | +5.02% | 1.39% | 188 | 48.4% | 9,670.60 |
| Skip only the first breakout of the UTC day (session counter) | +13.02% | 0.98% | 276 | 45.7% | 14,711.10 |
| No confirmation gate (every breakout) | +12.77% | 1.08% | 279 | 45.2% | 14,867.30 |

The partial exit with a breakeven stop is the clearest negative: it raises the win rate to 51.6% and still loses
2.27%, because the half that is banked at 1R no longer pays the commissions on the trades that stop or time out. The
same reasoning is why the submitted document has no trail. The session-based counter (skip the first breakout of each
UTC day) was the first form of the rule and was dropped for the swing-low reset: it changed little against no gate
at all (+13.02% against +12.77%, with almost the same trade count), because in a trending session the count passed on
nearly every later breakout.

## Limitations

- The dataset is synthetic and drifts upward strongly; returns here say nothing about a real market.
- Only one instrument and one timeframe were tested.
- Commissions are the main opponent on 1-minute bars: 10,984.01 USDT against a gross result of 25,035.90 USDT.
- The daily loss limit did not trigger on this sample, so its behaviour in a losing regime is untested here.
- The results were produced on Linux x64 with .NET SDK 10.0.405; the document, the engine and the generator are
  platform independent and CI validates the document on every platform.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | The strategy document (schema 2.0), the submitted defaults. |
| `backtest.json` | The runnable Engine backtest configuration for the reported run. |
| `result.json` | The Engine's JSON result for that configuration. |
| `README.md` | This file. |

## AI disclosure

AI tools were used in preparing this contribution. The document was validated, the backtest was run, the test suite
was built and run, and every figure above was read from the submitted `result.json` on the contributor's own machine.
