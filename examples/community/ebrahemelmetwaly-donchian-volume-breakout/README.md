# Donchian volume breakout

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It is a
**long-horizon channel breakout that requires participation proof**: a close
through the prior 55-bar high is only bought when volume is statistically
elevated, on-balance volume is rising, and the close is above the day's
VWAP — and it refuses the breakout when price has already run too far, so
the entry is a breakout and not a chase.

This is not a parameter change to a shipped example. The breakout-retest
example buys a 20-bar range break with an RSI cap, stops under the range
low, targets 2R and trails to breakeven after 1R. This document uses a
55-bar Donchian channel (excluding the current bar, so the close itself must
clear every prior high), has no RSI condition and no retest, confirms with
two independent volume measures (volume z-score and OBV slope) plus a VWAP
agreement gate and a rate-of-change chase cap, and exits with a wide 3 ATR
stop, a 4R target and an ATR trail — a trend-continuation exit, not a
breakeven one. It is also a different regime from my squeeze-trend-release
submission: there is no volatility-compression state here; the trigger is a
new multi-hour high with volume behind it.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (`barClose`); no tick evaluation

## Entry

All of the following must hold on the same bar close, in the `entry` phase:

1. **Channel break.** The close crosses above the upper Donchian channel
   (`channelPeriod = 55`, `excludeCurrent = true`): the close is higher than
   every high of the previous 55 bars, confirmed at the bar close.
2. **Volume surge.** The z-score of bar volume over 50 bars is at least
   `volumeZMin = 0.8` — the breakout bar trades statistically more than a
   typical bar, so the new high is being accepted, not drifted into on thin
   volume.
3. **Accumulation.** The slope of on-balance volume over 10 bars is positive,
   so signed volume has been flowing in ahead of the break.
4. **Value agreement.** The close is above the day's VWAP
   (daily-resetting `ind.vwap`).
5. **Chase cap.** The 10-bar rate of change is below `rocMaxPct = 1.5%`. If
   price has already travelled that far in ten minutes, the breakout is
   extended and the strategy waits for the next one instead of chasing.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`), a 60-bar cooldown after a losing close
(`risk.cooldown`), and realised losses for the UTC day below 0.5% of the free
balance (`risk.dailyLoss`). The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Initial stop:** entry price − 3 × ATR(14) (`stopAtr`) — wide, because a
  55-bar breakout that is real should not be shaken out by ordinary noise.
- **Target:** 4R (`targetR`), where R is the entry-to-stop distance.
- **Trail:** after the trade is 2R in profit, the stop trails 3 × ATR(14)
  behind the bar close (`trailAtr`) and never loosens, letting a genuine
  trend run past the target area while protecting most of the move.
- **Time stop:** close after 480 bars (`timeStopBars`, eight hours on this
  timeframe) if neither stop nor target has resolved the trade — a breakout
  that goes nowhere for eight hours has failed as a breakout.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at
entry − 3 × ATR costs `riskPct = 0.05%` of the free USDT balance. The small
percentage is deliberate for 1-minute bars, where 3 × ATR is only a fraction
of a percent of price; a larger risk percentage would imply a notional larger
than a spot account can hold. As a hard guardrail the estimated order value
is additionally capped at 25% of the free balance (`maxPercentOfBalance`),
which bounds the position if ATR collapses. Starting balance for the
submitted run is **100,000 USDT and no BTC**, and no position is open at the
end, so the ending USDT balance is the whole account value.

Every parameter above is declared in `strategy.json` with a label, range and
step, so a sweep can vary the channel, volume threshold, chase cap, stop,
target, trail, time stop and cooldown without editing node wiring.

## Dataset

The submitted result uses the repository's own seeded synthetic catalog, so
any reviewer can regenerate the same input bars locally; no external or
subscription data is involved and nothing needs redistributing.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-donchian-volume-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-donchian-volume-breakout/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-donchian-volume-breakout/result.json`; the
submitted `result.json` beside this README is that file from the run
described here. Validation reports:

```text
Donchian volume breakout: valid (0 warnings)
```

The backtest was run twice from the same catalog and configuration. The two
`result.json` files are identical apart from `runStarted`, `runFinished` and
`elapsedSeconds`; every figure below reproduced exactly.

## Checkable figures

All money figures are in **USDT**. A reviewer rerunning the commands above
should see:

| Figure | Value |
| --- | ---: |
| Bars processed (`iterations`) | 10,000 |
| Orders (`totalOrders`) | 78 |
| Fills | 56 |
| Positions (closed / open) | 26 (26 / 0) |
| Winners / losers | 19 / 7 |
| Win rate | 73.1% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 101,263.6750723 USDT |
| Realised P&L (`realizedPnl`) | 1,263.6750723 USDT |
| Total commissions (`totalCommissions`) | 576.41638111 USDT |
| Maximum drawdown (`maxDrawdown`) | 291.9028218 USDT (0.291%) |
| Profit factor | 3.5076 |
| Average position duration | 10,213.8461538 seconds |

## Honest limitations

The result is positive, but it is **not** evidence of an edge, and it is
submitted as reproducibility evidence only. The catalog is a seeded
synthetic random walk, and its generator has a slight upward drift
(`TestData.RandomWalkBars` draws each bar's drift from
`(random - 0.48) * price * 0.002`), so any long-only breakout document is
swimming with that current for the whole 10,000 bars; the volume series is
also independent noise, so the volume-surge and OBV gates are filtering on
random numbers here rather than real participation. A 73.1% win rate and a
3.51 profit factor on this input say the machinery executes and reproduces,
nothing about live markets. What the run does demonstrate is that the
document validates with no warnings, the Donchian cross, volume z-score, OBV
slope, VWAP and chase-cap gates, risk sizing, ATR stop/target/trail/time-stop
and the cooldown all execute through the Engine, and the figures reproduce
exactly on a rerun — with 0.1% taker fees charged in full throughout
(576.42 USDT of commissions). Judging whether the idea has an edge needs
real market data over a much longer window, which is deliberately not
claimed here. Do not trade this document with real funds on the basis of
this synthetic run.
