# EMA pullback trend continuation

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It does not buy a
trend starting; it buys an *already established uptrend after a shallow
pullback*, only on the bar where price reclaims the pullback EMA.

This is not a parameter change to the shipped EMA-cross example. There is no
fast/slow EMA crossover signal and no exit on an opposite cross. The state
that makes the strategy distinct is the **armed pullback**: price must first
dip below EMA(21) — but by no more than 0.4% — while the longer trend stays
intact, that state is latched, and it expires 20 bars after the last
pullback bar if no reclaim happens. A reclaim without a preceding armed
pullback is not a trade, and a deep dip that breaks the shallow-pullback
bound does not arm one either.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (`barClose`); no tick evaluation

## Entry

The entry conditions live in the `entry` phase, so they are inactive while a
position is open and the pullback latch is reset when the strategy returns
to that phase.

1. **Trend regime.** The close is above EMA(100) (`trendPeriod`), EMA(21)
   (`pullbackPeriod`) is above EMA(100), and the EMA(100) slope over 10 bars
   is positive. All three must hold both when the pullback arms and when it
   triggers, so a pullback that turns into a trend break cannot be bought.
2. **Pullback (arming).** The close is below EMA(21) but no more than
   `maxPullbackPct = 0.4%` below it (distance to EMA(21), in percent), while
   the trend regime above holds. A `flow.latch` then stays armed until
   20 bars (`pullbackMemoryBars`) after the last such bar.
3. **Reclaim (trigger).** The close crosses back above EMA(21) on that bar
   (`cond.cross`, confirmed at the bar close).
4. **Trend quality.** ADX(14) ≥ 18 (`adxMin`) and +DI > −DI.
5. **Momentum recovered, not exhausted.** RSI(14) is between 45
   (`rsiMin`) and 70 (`rsiMax`) on the reclaim bar: momentum has turned back
   up with price, but the move is not already overbought.
6. **Extension guard.** The close is less than 0.25% above EMA(21)
   (`maxExtensionPct`), so the strategy does not chase a reclaim bar that
   has already run far from the level it reclaimed.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`), a 45-bar cooldown after a losing close
(`risk.cooldown`), and realised losses for the UTC day below 0.5% of the
free balance (`risk.dailyLoss`). The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Initial stop:** entry price − 2 × ATR(14) (`stopAtr`).
- **Target:** 2.5R (`targetR`), where R is the entry-to-stop distance.
- **Trail:** after the trade is 1.25R in profit, the stop trails
  2 × ATR(14) behind the bar close (`trailAtr`) and never loosens.
- **Time stop:** close after 180 bars (`timeStopBars`, three hours on this
  timeframe) if neither stop nor target has resolved the trade — a reclaim
  that does not continue is treated as a failed continuation.

When the position closes, the strategy returns to the entry phase and must
observe a fresh armed pullback before it can trade again.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at
entry − 2 × ATR costs `riskPct = 0.05%` of the free USDT balance. The small
percentage is deliberate for 1-minute bars, where 2 × ATR is only a fraction
of a percent of price; a larger risk percentage would imply a notional
larger than a spot account can hold. As a hard guardrail the estimated
order value is additionally capped at 25% of the free balance
(`maxPercentOfBalance`), which bounds the position if ATR collapses.
Starting balance for the submitted run is **100,000 USDT and no BTC**, so the
ending USDT balance is the whole account value.

Every parameter above is declared in `strategy.json` with a label, range and
step, so a sweep can vary the EMA periods, pullback depth and memory, gates,
stop, target, trail, time stop and cooldown without editing node wiring.

## Dataset

The submitted result uses the repository's own seeded synthetic catalog, so
any reviewer can regenerate equivalent input bars locally; no external or
subscription data is involved and nothing needs redistributing. **This is
synthetic data, not real market data.**

- Generator: `examples/Bytex.Examples` (`write-sample-catalog`), which writes
  the SIM BTCUSDT instrument and `TestData.RandomWalkBars` minute bars.
- Bars: 10,000 one-minute bars, 2025-01-01T00:01:00Z to
  2025-01-07T22:40:00Z.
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
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-ema-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-ema-pullback/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-ema-pullback/result.json`; the submitted
`result.json` beside this README is that file from the first of the two runs
described here. Validation reports:

```text
EMA pullback trend continuation: valid (0 warnings)
```

(Without `--catalog` it also validates, with an `INFO CONTEXT_SKIPPED` note
that instrument and data checks were skipped.)

The backtest was run **twice** from the same catalog and configuration. The
two `result.json` files are identical apart from `runStarted`,
`runFinished` and `elapsedSeconds`; every figure below reproduced exactly in
both runs.

## Checkable figures

All money figures are in **USDT**. A reviewer rerunning the commands above
should see, in both runs:

| Figure | Value |
| --- | ---: |
| Bars in catalog | 10,000 |
| Iterations (`iterations`, data elements processed) | 20,000 |
| Orders (`totalOrders`) | 171 |
| Fills | 144 |
| Positions (closed / open) | 57 (57 / 0) |
| Winners / losers | 21 / 36 |
| Win rate | 36.8% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 98,769.10879107 USDT |
| Realised P&L (`realizedPnl`) | −1,230.89120893 USDT (−1.23089120893%) |
| Total commissions (`totalCommissions`) | 1,906.14987502 USDT |
| Maximum drawdown (`maxDrawdown`) | 1,328.76957843 USDT (1.328%) |
| Profit factor | 0.5156 |
| Average position duration | 2,242.1052631 seconds |

## Honest limitations

**The result is negative**, and it is submitted as reproducibility evidence,
not as a profitability claim. The catalog is a seeded synthetic random walk:
it contains no real trend structure for a pullback-continuation rule to
exploit, the strategy trades often on 1-minute bars (57 positions), and the
0.1% taker fee is charged in full on every fill — commissions of
1,906.15 USDT are larger than the entire net loss. What the run does
demonstrate is that the document validates with no warnings, the
trend-regime, armed-pullback latch and expiry, reclaim trigger, RSI/ADX and
extension gates, risk sizing, ATR stop/target/trail/time-stop and the
cooldown all execute through the Engine, and the figures reproduce exactly
on a rerun. Judging whether the idea has an edge needs real market data over
a much longer window, which is deliberately not claimed here. Do not trade
this document with real funds on the basis of this synthetic run.
