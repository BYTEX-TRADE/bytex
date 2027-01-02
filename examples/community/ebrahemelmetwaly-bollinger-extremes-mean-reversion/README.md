# Bollinger extremes mean-reversion

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It is a
**mean-reversion** strategy that does not buy the first touch of the lower
Bollinger Band and does not buy while price is still outside the band. A
double extreme first *arms* the strategy; only the later reclaim bar — the
close crossing back above the lower band — can trigger an entry, and only
while the mean it is reverting to is not falling away, volatility is not in
a climax, and there is enough room to that mean to matter after fees.

This is not a parameter change to a shipped example, and it is a different
regime from my other community entries: the squeeze-trend-release document
buys a close through the *upper* band after volatility compression, with
the trend; the VWAP z-score fade buys a rejection bar below daily VWAP with
no Bollinger state at all. Here the state is a latched, expiring excursion
outside a 2.5-standard-deviation band confirmed by CCI, the trigger is the
reclaim of that band, the guards are the slope of the band middle and the
z-score of band width, the stop is anchored below the lower band rather
than measured from the entry, and the target is the band middle at entry.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close (`barClose`); no tick evaluation
- Note on the indicator: the Engine's `ind.bbands` computes its middle and
  standard deviation from each bar's *typical price* ((high + low + close)
  / 3), while the excursion and reclaim conditions compare the bar *close*
  against the resulting lower band. That is stated exactly as wired.

## Entry

The strategy runs in an `entry` phase with a latched excursion state
(`flow.latch`, reset when the phase is re-entered after a position closes,
so every trade needs a fresh extreme):

1. **Double extreme (arming).** A bar close below the lower Bollinger Band
   (`bandPeriod = 20`, `bbK = 2.5` standard deviations) *and* CCI(20) at or
   below `cciMax = -120` on the same bar. Either condition alone does not
   arm the strategy: the band says price is statistically far from its
   mean, CCI says the move is extreme in mean-deviation terms as well.
2. **Expiry.** The latch expires `excursionMemoryBars = 15` bars after the
   last extreme bar (`cond.time.afterBars`). A reclaim that arrives much
   later is a different market, not the snap-back of this excursion, and a
   close that stays outside the band until expiry produces no trade at all.
3. **Reclaim trigger.** The close crosses back above the lower band
   (`cond.cross`, direction `above`, confirmed on the bar close). The
   strategy never catches the fall outside the band; it pays a slightly
   worse price for evidence that buyers have taken price back inside.
4. **Mean not falling away.** The slope of the band middle over 10 bars is
   at least `minMiddleSlopePct = -0.02%` per bar. Reverting to a mean that
   is dropping fast is chasing a moving target downwards.
5. **No volatility climax.** The z-score of Bollinger band width
   (`bb:width`, (upper − lower) / middle) over 50 bars is at most
   `maxWidthZ = 1`. An extreme printed while width itself is exploding is
   more likely a trend leg than an over-stretch.
6. **Room after fees.** The band middle is more than
   `minRoomPct = 0.25%` above the reclaim close. The round-trip taker fee
   in the submitted configuration is 0.2%, so a smaller gap to the target
   cannot pay for itself even if the reversion works perfectly.

Risk gates must also pass on the reclaim bar: no open position on the
instrument (`risk.maxPositions = 1`), a 45-bar cooldown after a losing
close (`risk.cooldown`), and realised losses for the UTC day below 0.5% of
the free balance (`risk.dailyLoss`). The order itself is `onlyWhenFlat`.
If any gate fails on the reclaim bar, that excursion is missed — the cross
only fires once — which is deliberate: the strategy does not chase a
reclaim several bars later at a worse price.

## Exit

`risk.exit` manages every position from its fill:

- **Target:** the Bollinger middle band at entry (`target.unit = level`,
  wired to `bb:middle`). Reversion to the mean is the whole thesis, so
  reaching the mean finishes the trade rather than a fixed R multiple.
- **Initial stop:** the lower band at entry minus 2 × ATR(14)
  (`stop.anchor = level`, `stopLevel` wired to `bb:lower`,
  `stopBufferAtr = 2`). A renewed excursion well beyond the band that was
  just reclaimed invalidates the trade; the buffer keeps ordinary
  1-minute noise around the band from stopping it out immediately.
- **Breakeven trail:** after the trade is 1R in profit, the stop moves to
  the entry price and never loosens.
- **Time stop:** close after 90 bars (`timeStopBars`). An extreme that has
  not reverted to its mean within 90 minutes on this timeframe is not
  snapping back, and holding longer only pays fees to wait.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so a stop-out at the lower
band minus 2 × ATR costs `riskPct = 0.02%` of the free USDT balance. The
percentage is deliberately smaller than in my trend entries because the
entry sits just above the lower band, so the entry-to-stop distance is
only a little over 2 × ATR — a fraction of a percent of price on 1-minute
bars — and a larger risk percentage would imply a notional whose 0.1%
taker fees dwarf the room to the middle band. As a hard guardrail the
estimated order value is additionally capped at 25% of the free balance
(`maxPercentOfBalance`). Starting balance for the submitted run is
**100,000 USDT and no BTC**, and no position is open at the end, so the
ending USDT balance is the whole account value.

Every parameter above is declared in `strategy.json` with a label, range
and step, so a sweep can vary the band, CCI threshold, excursion memory,
slope/width/room guards, stop buffer, time stop and cooldown without
editing node wiring.

## Dataset

The submitted result uses the repository's own seeded synthetic catalog, so
any reviewer can regenerate the same input bars locally; no external or
subscription data is involved and nothing needs redistributing.

- Generator: `examples/Bytex.Examples` (`write-sample-catalog`), which
  writes the SIM BTCUSDT instrument and `TestData.RandomWalkBars` minute
  bars.
- Bars: 10,000 one-minute bars, 2025-01-01T00:01:00Z to
  2025-01-07T22:40:00Z.
- Seed: **7** (the generator default), start price **50,000 USDT**, first
  bar after 2025-01-01T00:00:00Z.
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-bollinger-extremes-mean-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-bollinger-extremes-mean-reversion/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes
`reports/ebrahemelmetwaly-bollinger-extremes-mean-reversion/result.json`;
the submitted `result.json` beside this README is that file from the run
described here. Validation reports:

```text
Bollinger extremes mean-reversion: valid (0 warnings)
```

The same validation without `--catalog` also reports
`valid (0 warnings)`. The backtest was run twice from the same catalog and
configuration. The two `result.json` files are identical apart from
`runStarted`, `runFinished` and `elapsedSeconds`; every figure below
reproduced exactly in both runs.

## Checkable figures

All money figures are in **USDT**. A reviewer rerunning the commands above
should see:

| Figure | Value |
| --- | ---: |
| Bars processed (`iterations`) | 10,000 |
| Orders (`totalOrders`) | 12 |
| Fills | 8 |
| Positions (closed / open) | 4 (4 / 0) |
| Winners / losers | 2 / 2 |
| Win rate | 50.0% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 99,935.61362057 USDT |
| Realised P&L (`realizedPnl`) | −64.38637943 USDT |
| Total commissions (`totalCommissions`) | 51.74629254 USDT |
| Maximum drawdown (`maxDrawdown`) | 84.60662129 USDT (0.085%) |
| Profit factor | 0.0549 |
| Average position duration | 1,290 seconds |

Both winning positions exited at the middle-band target and both losing
positions exited at the stop; no position needed the time stop.

## Honest limitations

The result is negative, and it is submitted as reproducibility evidence,
not a profitability claim. The catalog is a seeded synthetic random walk:
it has no real exhaustion, order-flow or mean-reversion structure for an
extreme to revert from, so a close outside a 2.5σ band is mostly just a
random walk having wandered. The economics are also tight by construction
on 1-minute bars — the two target exits gained only about 0.6 and 3.1 USDT
net because the middle band was barely more than the 0.2% round-trip fee
above the entry, while the two stop exits lost about 35.4 and 32.8 USDT;
commissions of 51.75 USDT are most of the 64.39 USDT realised loss. That
asymmetry is the main lesson of the run: at this timeframe and fee level,
reverting only to the middle band leaves almost no margin, and any real
version would need a wider target, lower fees, or a longer timeframe. The
sample is also very small — 4 positions in 10,000 bars, because a double
extreme, a prompt reclaim, a flat mean, calm width and 0.25% of room
rarely align — so no statistical conclusion about the idea can be drawn
from this run either way. What the run does demonstrate is that the
document validates with no warnings, the latched excursion, expiry,
reclaim trigger, slope/width/room guards, risk sizing, band-anchored stop,
middle-band target, breakeven trail, time stop and cooldown all execute
through the Engine, and the figures reproduce exactly on a rerun. Judging
whether the idea has an edge needs real market data over a much longer
window, which is deliberately not claimed here. Do not trade this document
with real funds on the basis of this synthetic run.
