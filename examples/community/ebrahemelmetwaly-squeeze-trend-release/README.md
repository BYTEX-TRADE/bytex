# Squeeze trend release

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It trades only
*volatility compression that releases in the direction of an already-rising
trend*, and it refuses the release when the move is already extended.

This is not a parameter change to a shipped example. There is no EMA
crossover signal (the EMA is only a trend gate), no range-high breakout and
no support level. The state that makes the strategy distinct is the
**armed squeeze**: Bollinger Bands must sit inside the Keltner Channel for
five consecutive bars, that state is latched, and it expires 30 bars after
the squeeze ends if no release happens.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (`barClose`); no tick evaluation

## Entry

All of the following must hold on the same bar close. The entry conditions
live in the `entry` phase, so they are inactive while a position is open and
the squeeze latch is reset when the strategy returns to that phase.

1. **Compression (arming).** Bollinger Bands (20, 2σ) are strictly inside the
   Keltner Channel (20, 2 × ATR(10)): upper band below the Keltner upper and
   lower band above the Keltner lower, for `squeezeHoldBars = 5` consecutive
   bars. A `flow.latch` then stays armed until 30 bars
   (`squeezeMemoryBars`) after the last squeezed bar.
2. **Release.** The close crosses above the upper Bollinger Band on that bar
   (`cond.cross`, confirmed at the bar close).
3. **Trend gate.** The close is above EMA(100) and the EMA(100) slope over
   10 bars is positive.
4. **Trend quality.** ADX(14) ≥ 20 and +DI > −DI.
5. **Participation.** Money Flow Index(14) > 55, so volume-weighted flow is
   already accumulating rather than distributing into the release.
6. **Exhaustion guard.** The close is less than 0.5% above the Bollinger
   middle band, so the strategy does not chase a close that has already run
   far from its mean.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`), a 60-bar cooldown after a losing close
(`risk.cooldown`), and realised losses for the UTC day below 0.5% of the free
balance (`risk.dailyLoss`). The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Initial stop:** entry price − 2.5 × ATR(14) (`stopAtr`).
- **Target:** 3R (`targetR`), where R is the entry-to-stop distance.
- **Trail:** after the trade is 1.5R in profit, the stop trails 2.5 × ATR(14)
  behind the bar close (`trailAtr`) and never loosens.
- **Time stop:** close after 240 bars (`timeStopBars`, four hours on this
  timeframe) if neither stop nor target has resolved the trade — a release
  that does not follow through is treated as a failed release.

When the position closes, the strategy returns to the entry phase and must
observe a fresh five-bar squeeze before it can trade again.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at
entry − 2.5 × ATR costs `riskPct = 0.05%` of the free USDT balance. The
small percentage is deliberate for 1-minute bars, where 2.5 × ATR is only a
fraction of a percent of price; a larger risk percentage would imply a
notional larger than a spot account can hold. As a hard guardrail the
estimated order value is additionally capped at 25% of the free balance
(`maxPercentOfBalance`), which bounds the position if ATR collapses.
Starting balance for the submitted run is **100,000 USDT and no BTC**, so the
ending USDT balance is the whole account value.

Every parameter above is declared in `strategy.json` with a label, range and
step, so a sweep can vary the squeeze, gates, stop, target, trail, time stop
and cooldown without editing node wiring.

## Dataset

The submitted result uses the repository's own seeded synthetic catalog, so
any reviewer can regenerate byte-equivalent input bars locally; no external
or subscription data is involved and nothing needs redistributing.

- Generator: `examples/Bytex.Examples` (`write-sample-catalog`), which writes
  the SIM BTCUSDT instrument and `TestData.RandomWalkBars` minute bars.
- Bars: 5,000 one-minute bars, 2025-01-01T00:01:00Z to
  2025-01-04T11:20:00Z.
- Seed: **7** (the generator default), start price **50,000 USDT**, first bar
  after 2025-01-01T00:00:00Z.
- Instrument fees in the generated catalog: maker 0.001, taker 0.001.
  `backtest.json` states the same rates explicitly as custom fees
  (0.1% maker, 0.1% taker) rather than relying on the catalog default.
- Fill assumptions in `backtest.json`: `barExecution = ohlcPath`,
  `barVolumeShare = 0.1`, `probFillOnLimit = 1`, `probSlippage = 0`,
  `fillModelSeed = 42`, cash account, netting OMS, no leverage.
- Engine commit used for the submitted run:
  `3019939dab7045b6fc9102ba1a93f1e6407f760e` (the `main` this branch is
  based on).

## Reproduce the run

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-squeeze-trend-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-squeeze-trend-release/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-squeeze-trend-release/result.json`; the
submitted `result.json` beside this README is that file from the run
described here. Validation reports:

```text
Squeeze trend release: valid (0 warnings)
```

The backtest was run twice from the same catalog and configuration. The two
`result.json` files are identical apart from `runStarted`, `runFinished` and
`elapsedSeconds`; every figure below reproduced exactly.

## Checkable figures

All money figures are in **USDT**. A reviewer rerunning the commands above
should see:

| Figure | Value |
| --- | ---: |
| Bars processed (`iterations`) | 5,000 |
| Orders (`totalOrders`) | 70 |
| Fills | 53 |
| Positions (closed / open) | 23 (23 / 0) |
| Winners / losers | 11 / 12 |
| Win rate | 47.8% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 99,666.36007689 USDT |
| Realised P&L (`realizedPnl`) | −333.63992311 USDT |
| Total commissions (`totalCommissions`) | 607.0551704 USDT |
| Maximum drawdown (`maxDrawdown`) | 451.16018796 USDT (0.451%) |
| Profit factor | 0.6346 |
| Average position duration | 4,703.4782608 seconds |

## Honest limitations

The result is negative, and it is submitted as reproducibility evidence, not
as a profitability claim. The catalog is a seeded synthetic random walk: it
contains no real market structure for a squeeze to exploit, while the 0.1%
taker fee is charged in full on every fill — commissions of 607.06 USDT are
the largest single drag in the run. What the run does demonstrate is that
the document validates with no warnings, the arming/expiry latch, trend and
participation gates, risk sizing, ATR stop/target/trail/time-stop and the
cooldown all execute through the Engine, and the figures reproduce exactly
on a rerun. Judging whether the idea has an edge needs real market data over
a much longer window, which is deliberately not claimed here. Do not trade
this document with real funds on the basis of this synthetic run.
