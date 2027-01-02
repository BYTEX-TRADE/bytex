# ROC+MACD momentum

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It is a
**dual-horizon momentum agreement** strategy: a MACD signal-line cross is
the trigger, but the cross is only taken while a second, independent
momentum measure — rate of change — agrees that price has genuinely
travelled, without having already travelled so far that the entry would be
chasing an exhausted move. The organising idea is agreement between two
different momentum constructions (an EMA-difference oscillator and a
percentage-change measure), gated by an anti-chase band, not a single
indicator threshold.

This is a different regime from my other community submissions. The
squeeze-trend-release (#7593) trades volatility compression releasing with
the trend; the VWAP z-score fade (#7611) is mean reversion against a
stretch and refuses trending markets; the Donchian volume breakout (#7612)
buys a rolling channel break; the session range breakout (#7618) is
organised by time of day. This document has no compression state, no mean
reversion, no channel and no session: its state is momentum itself,
measured two ways, and its trigger is the bar where the faster measure
turns up through its signal line while the slower percentage measure is
already inside a thrust band. It is also the opposite bet from a ROC
divergence entry: there, price and ROC disagree on purpose and the entry
is early, before momentum turns; here price, ROC and MACD must all agree
and the entry is deliberately late enough that momentum has confirmed —
the ROC cap is what stops "confirmed" from becoming "exhausted".

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close; no tick evaluation
  (`cond.cross` uses `confirm = barClose`)

## Entry

All of the following must hold on the same bar close, in the `entry` phase:

1. **MACD cross (the trigger).** MACD(12,26,9) crosses above its signal
   line on this bar (`cond.cross`, direction `above`). The trigger is the
   event, not the state: each momentum turn gets one entry attempt
   instead of the strategy re-entering for as long as conditions stay
   true.
2. **ROC thrust.** ROC(20) is at least `rocMinPct = +0.15%`: price has
   actually travelled over the last 20 bars, so the cross is not just EMA
   noise around a flat price.
3. **ROC not exhausted (anti-chase cap).** ROC(20) is at most
   `rocMaxPct = +0.8%`: if price has already moved further than that in
   20 bars, the cross is late and the strategy stands aside rather than
   buying the end of a parabolic push.
4. **Slower trend agrees.** The MACD line itself is above zero, so the
   fast EMA is above the slow EMA. A signal cross below zero — a bounce
   inside a downtrend — is not taken.
5. **Still accelerating.** The slope of the MACD histogram over
   `histSlopeLookback = 3` bars is positive (`ind.slope`), so short-term
   momentum is still building into the cross rather than rolling over.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`), at least `cooldownBars = 30` bars since any
position closed (`risk.cooldown` with `afterAnyClose = true`, so the same
thrust episode is not immediately re-entered after an exit), and realised
losses for the UTC day below 0.5% of the free balance (`risk.dailyLoss`).
The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Initial stop:** entry minus `stopAtr = 2` × ATR(14), wired as an
  entry-anchored ATR stop; the same stop price (close − 2 × ATR) is fed
  to the order node for sizing.
- **Target:** 2.5R (`targetR`), where R is the entry-to-stop distance.
- **Trail:** after the trade is 1R in profit, the stop trails
  `trailAtr = 2` × ATR(14) behind the bar close and never loosens.
- **Time stop:** close after 240 bars (`timeStopBars`, four hours) if
  neither stop nor target has resolved the trade. Momentum that has not
  paid within four hours on 1-minute bars is treated as finished.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at
entry − 2 × ATR costs `riskPct = 0.05%` of the free USDT balance, with a
hard guardrail capping the estimated order value at 25% of the free
balance (`maxPercentOfBalance`) — the same sizing as my other community
entries, so the runs stay comparable. Starting balance for the submitted
run is **100,000 USDT and no BTC**, and no position is open at the end, so
the ending USDT balance is the whole account value. One honest caveat on
the sizing at this timeframe: 2 × ATR on 1-minute bars is a small fraction
of price, so the 25% notional cap, not the 0.05% risk budget, is what
usually binds, and a 0.1% fee on that notional is large next to the risk
budget. That is visible in the figures below and is a real weakness of
running this document on 1-minute bars with these fees, not something the
result hides.

Every numeric threshold above is declared in `strategy.json` with a label,
range and step, so a sweep can vary the ROC period and band, the MACD
periods, the histogram-slope lookback, stop, target, trail, time stop and
cooldown without editing node wiring. The parameters are the standard
MACD(12,26,9) and a round ROC(20) band chosen before the run; they were
not optimised against the submitted dataset.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-roc-macd-momentum/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-roc-macd-momentum/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-roc-macd-momentum/result.json`; the
submitted `result.json` beside this README is that file from the run
described here. Validation reports:

```text
ROC+MACD momentum: valid (0 warnings)
```

The backtest was run twice from the same catalog and configuration. The
two `result.json` files are identical apart from `runStarted`,
`runFinished` and `elapsedSeconds`; every figure below reproduced exactly.

## Checkable figures

All money figures are in **USDT**. A reviewer rerunning the commands above
should see:

| Figure | Value |
| --- | ---: |
| Bars processed (`iterations`) | 10,000 |
| Orders (`totalOrders`) | 165 |
| Fills | 137 |
| Positions (closed / open) | 55 (55 / 0) |
| Winners / losers | 21 / 34 |
| Win rate | 38.2% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 98,899.48275921 USDT |
| Realised P&L (`realizedPnl`) | −1,100.51724079 USDT |
| Total commissions (`totalCommissions`) | 1,839.38699804 USDT |
| Maximum drawdown (`maxDrawdown`) | 1,208.36952388 USDT (1.208%) |
| Profit factor | 0.5307 |
| Expectancy | −20.009404378 USDT |
| Average position duration | 1,862 seconds |

The 55 entries run from 03:41 UTC on 1 January to 17:18 UTC on 7 January.
By `exitReason`, 12 positions closed at the 2.5R target (all 12 winners,
+1,093.11 USDT combined) and 43 closed at a stop (9 winners and 34 losers,
−2,193.63 USDT combined; the winning stop exits are the trailing stop
having moved into profit). No position reached the 240-bar time stop.

## Honest limitations

The result is negative — **−1,100.52 USDT (−1.10%)** — and it is submitted
as reproducibility evidence, not as a profitability claim. Commissions
alone were 1,839.39 USDT, more than the whole loss, so before fees the
trades were about +739 USDT on this input; but that gross figure deserves
no credit either, because the catalog is a seeded synthetic random walk
with a slight upward drift (`TestData.RandomWalkBars` draws each bar's
drift from `(random - 0.48) * price * 0.002`), which flatters any long-only
momentum rule, and a random walk has no real momentum persistence for the
ROC/MACD agreement to exploit — the two measures agreeing on noise is
still noise. What the run does show plainly is the cost problem: 55 round
trips in seven days at 0.1% per side, with the 25% notional cap binding
on 1-minute bars, means fees consume more than the gross move captured.
Whether dual-horizon momentum agreement has an edge needs real market
data, a timeframe where 2 × ATR is not dwarfed by the fee, and a much
longer window; none of that is claimed here. What the run does
demonstrate is that the document validates with no warnings, the MACD
cross, ROC thrust band, histogram-slope gate, cooldown, risk sizing, ATR
stop, target and trail all execute through the Engine, and the figures
reproduce exactly on a rerun — with 0.1% taker fees charged in full
throughout. Do not trade this document with real funds on the basis of
this synthetic run.
