# VWAP z-score fade

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It is a
**mean-reversion fade**: it buys only a close that is statistically stretched
below its own recent mean *and* below the day's volume-weighted average
price, after the bar itself shows buyers rejecting the low, and only while
the market is not trending strongly enough for fading to be fighting a trend.

This is not a parameter change to a shipped example. The support-bounce
example waits above a range low and targets the range midpoint; this document
has no range and no support level. Its state is a statistical stretch
(z-score of the close), its value reference is the daily VWAP, its trigger is
a rejection bar (bullish engulfing or pin bar), its regime guard refuses
strong trends (ADX), and its profit target is the rolling mean the stretch is
measured from — the trade is finished when price returns to that mean, which
is the whole thesis.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (`barClose`); no tick evaluation

## Entry

All of the following must hold on the same bar close, in the `entry` phase:

1. **Statistical stretch.** The z-score of the close over `zPeriod = 50` bars
   is at or below `zEntry = -1.6` — the close sits at least 1.6 standard
   deviations under its 50-bar mean.
2. **Value discount.** The close is more than `vwapDiscountPct = 0.1%` below
   the day's VWAP (daily-resetting `ind.vwap`), so the fade is buying below
   where the day's volume actually traded, not just below a moving average.
3. **Rejection trigger.** The bar is a bullish engulfing bar or a bullish pin
   bar (lower wick at least 60% of the range, body at most 35%). The strategy
   does not catch the fall blindly; it waits for the bar to show the low
   being rejected.
4. **Oversold confirmation.** RSI(14) ≤ `rsiMax = 40`.
5. **Regime guard.** ADX(14) < `adxMax = 28`. In a strong trend a stretched
   close is usually continuation, not exhaustion, so the fade stands aside.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`), a 30-bar cooldown after a losing close
(`risk.cooldown`), and realised losses for the UTC day below 0.5% of the free
balance (`risk.dailyLoss`). The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Target:** the 50-bar simple moving average at entry (`target.unit =
  level`, wired to the same mean the z-score is measured from). Reversion to
  the mean is the exit, not a fixed R multiple.
- **Initial stop:** entry price − 2 × ATR(14) (`stopAtr`) — if the stretch
  keeps extending by two ATRs, the fade thesis is wrong.
- **Breakeven trail:** after the trade is 1R in profit, the stop moves to the
  entry price and never loosens.
- **Time stop:** close after 120 bars (`timeStopBars`, two hours on this
  timeframe). A snap-back that has not happened in two hours is not coming
  on this timeframe, and holding longer only pays fees to wait.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at
entry − 2 × ATR costs `riskPct = 0.05%` of the free USDT balance. The small
percentage is deliberate for 1-minute bars, where 2 × ATR is only a fraction
of a percent of price; a larger risk percentage would imply a notional larger
than a spot account can hold. As a hard guardrail the estimated order value
is additionally capped at 25% of the free balance (`maxPercentOfBalance`),
which bounds the position if ATR collapses. Starting balance for the
submitted run is **100,000 USDT and no BTC**, and no position is open at the
end, so the ending USDT balance is the whole account value.

Every parameter above is declared in `strategy.json` with a label, range and
step, so a sweep can vary the stretch, discount, RSI/ADX gates, stop, time
stop and cooldown without editing node wiring.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-vwap-zscore-fade/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-vwap-zscore-fade/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-vwap-zscore-fade/result.json`; the submitted
`result.json` beside this README is that file from the run described here.
Validation reports:

```text
VWAP z-score fade: valid (0 warnings)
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
| Orders (`totalOrders`) | 21 |
| Fills | 18 |
| Positions (closed / open) | 7 (7 / 0) |
| Winners / losers | 3 / 4 |
| Win rate | 42.9% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 99,827.06531979 USDT |
| Realised P&L (`realizedPnl`) | −172.93468021 USDT |
| Total commissions (`totalCommissions`) | 240.47848163 USDT |
| Maximum drawdown (`maxDrawdown`) | 197.80943228 USDT (0.198%) |
| Profit factor | 0.3139 |
| Average position duration | 985.7142857 seconds |

## Honest limitations

The result is negative, and it is submitted as reproducibility evidence, not
as a profitability claim. The catalog is a seeded synthetic random walk: it
has no real order-flow exhaustion for a fade to exploit, the daily VWAP of a
random walk is close to a lagging average rather than a value anchor, and
the 0.1% taker fee is charged in full on every fill — commissions of
240.48 USDT exceed the realised loss, so fees alone more than explain the
negative result. The sample is also small: only 7 positions in 10,000 bars,
because the stretch, discount, rejection, RSI and ADX conditions rarely
align, so no statistical conclusion about the idea can be drawn from this run
either way. What the run does demonstrate is that the document validates
with no warnings, the stretch/discount/rejection/regime gates, risk sizing,
mean-level target, ATR stop, breakeven trail, time stop and cooldown all
execute through the Engine, and the figures reproduce exactly on a rerun.
Judging whether the idea has an edge needs real market data over a much
longer window, which is deliberately not claimed here. Do not trade this
document with real funds on the basis of this synthetic run.
