# Session range breakout

An original Engine v2 strategy document by
[@ebrahemelmetwaly](https://github.com/ebrahemelmetwaly). It is an
**opening-range style session breakout**: the UTC session opens at 00:00,
its first hour only forms the range, and the strategy then buys the first
accepted break to a new session high — at most once per session, and never
late in the session. Time of day is the organising idea, not an indicator
threshold: the same price action at 03:00 UTC is a trade and at 15:00 UTC
is ignored.

This is a different regime from my other community submissions. The
squeeze-trend-release (#7593) trades volatility compression releasing with
the trend at any hour; the VWAP z-score fade (#7611) is mean reversion
against a stretch; the Donchian volume breakout (#7612) buys a rolling
55-bar channel break whenever it occurs and can re-enter repeatedly. This
document has no compression state, no mean reversion and no rolling
channel: its reference levels are the session open and the high since the
00:00 UTC boundary (`level.session`), its entries are gated to
01:00–08:00 UTC (`cond.time.window`), and `cond.once` — reset only by the
session-start pulse, not by re-entering the entry phase — allows a single
attempt per session, so a failed breakout stands aside until tomorrow. It
is also not the shipped breakout-retest example, which buys a 20-bar range
break with an RSI cap at any time of day and stops under the range low;
here there is no RSI and no retest, and invalidation is a return to the
session open.

One definition matters. The catalog has no node that freezes the first
hour's high and low for the rest of the day, and `level.session`'s high
includes the current bar, so a close can never cross above it. The trigger
is therefore stated exactly as it is wired: a bar whose high equals the
session high (it has made or tied the highest high since 00:00) and whose
close is accepted near that high. At 01:00 the level being broken is the
opening hour's high; later in the entry window it is the high of the whole
session so far, so the range being broken expands as the session
progresses rather than staying frozen at the first hour. That is a
session-range breakout, not a textbook frozen opening-range breakout, and
it is labelled as such.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price bars,
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Evaluation: at each bar close; no tick evaluation
- Session: 00:00 UTC boundary (`level.session`), entry window
  01:00–08:00 UTC every day (`cond.time.window`)

## Entry

All of the following must hold on the same bar close, in the `entry` phase:

1. **Opening hour first.** No entry before 01:00 UTC: the first hour of
   the session forms the initial range and is never traded.
2. **New session high.** The bar's high is greater than or equal to the
   session high since 00:00 UTC. Because the session high includes the
   current bar, equality is the strongest statement available: this bar
   made the session's highest high.
3. **Close acceptance.** The close is within `closeNearHighAtr = 0.25` ×
   ATR(14) of the session high, so buyers held the break into the close
   instead of spiking and fading.
4. **Session direction established, not exhausted.** The close is more
   than 1 × ATR above the session open (the session is genuinely up, not
   noise around the open) and less than `extensionAtrMax = 8` × ATR above
   it (the move is not already spent).
5. **Expansion, not drift.** The z-score of bar volume over 50 bars is at
   least `volumeZMin = 0.5`, and the z-score of ATR(14) over 50 bars is at
   least `atrZMin = 0` — participation and range are both expanding into
   the break.
6. **Not late.** The bar time is inside 01:00–08:00 UTC. After 08:00 the
   strategy takes no new session risk, however clean the break looks.

Risk gates must also pass: no open position on the instrument
(`risk.maxPositions = 1`) and realised losses for the UTC day below 0.5%
of the free balance (`risk.dailyLoss`). The combined signal then passes
through `cond.once` with `resetOnPhaseEntry = false`, reset only by
`level.session`'s `sessionStart` pulse: **one entry attempt per UTC
session**. The order itself is `onlyWhenFlat`.

## Exit

`risk.exit` manages every position from its fill:

- **Initial stop:** the session open minus `stopBelowOpenAtr = 0.5` ×
  ATR(14), wired as a `level`-anchored stop on `session:open`. Returning
  to the open means the session breakout has failed; that, not an
  arbitrary ATR distance from entry, is the invalidation.
- **Target:** 2R (`targetR`), where R is the entry-to-stop distance.
- **Trail:** after the trade is 1R in profit, the stop trails
  `trailAtr = 2` × ATR(14) behind the bar close and never loosens.
- **Time stop:** close after 300 bars (`timeStopBars`, five hours) if
  neither stop nor target has resolved the trade. With entries ending at
  08:00 UTC, every trade is finished by 13:00 UTC the same day; nothing
  is carried into the late session or overnight.

## Position sizing and risk

Sizing is `riskPercent`: quantity is chosen so that a stop-out at the
session open minus 0.5 ATR costs `riskPct = 0.05%` of the free USDT
balance, using the same stop price the exit node will place. Because the
stop distance grows with how far above the open the entry is, a later,
more extended entry automatically trades smaller. As a hard guardrail the
estimated order value is additionally capped at 25% of the free balance
(`maxPercentOfBalance`). Starting balance for the submitted run is
**100,000 USDT and no BTC**, and no position is open at the end, so the
ending USDT balance is the whole account value.

Every numeric threshold above is declared in `strategy.json` with a
label, range and step, so a sweep can vary the volume and ATR expansion
gates, close-acceptance distance, extension cap, stop offset, target,
trail and time stop without editing node wiring. The session boundary
(00:00 UTC) and entry window (01:00–08:00 UTC) are node parameters, since
the document parameter system is numeric.

## Dataset

The submitted result uses the repository's own seeded synthetic catalog, so
any reviewer can regenerate the same input bars locally; no external or
subscription data is involved and nothing needs redistributing.

- Generator: `examples/Bytex.Examples` (`write-sample-catalog`), which
  writes the SIM BTCUSDT instrument and `TestData.RandomWalkBars` minute
  bars.
- Bars: 10,000 one-minute bars, 2025-01-01T00:01:00Z to
  2025-01-07T22:40:00Z — seven UTC sessions, of which the strategy
  entered four (3, 4, 6 and 7 January); on the other three no bar in the
  entry window satisfied every gate, and the once-per-session rule was
  never the binding constraint on a second trade because no first trade
  was taken.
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebrahemelmetwaly-session-range/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebrahemelmetwaly-session-range/backtest.json --output ./reports
```

Paths in `backtest.json` (`./catalog`, the document path and `./reports`)
are relative to the repository root, matching the commands above. The run
writes `reports/ebrahemelmetwaly-session-range/result.json`; the submitted
`result.json` beside this README is that file from the run described here.
Validation reports:

```text
Session range breakout: valid (0 warnings)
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
| Orders (`totalOrders`) | 14 |
| Fills | 8 |
| Positions (closed / open) | 4 (4 / 0) |
| Winners / losers | 2 / 2 |
| Win rate | 50.0% |
| Starting balance | 100,000 USDT |
| Ending balance (`endingBalance`) | 99,955.02956238 USDT |
| Realised P&L (`realizedPnl`) | −44.97043762 USDT |
| Total commissions (`totalCommissions`) | 50.197216 USDT |
| Maximum drawdown (`maxDrawdown`) | 153.10623393 USDT (0.153%) |
| Profit factor | 0.3721 |
| Average position duration | 12,345 seconds |

The four entries were taken at 03:10 UTC on 3 January, 01:25 on
4 January, 01:55 on 6 January and 01:18 on 7 January — all inside the
01:00–08:00 window, one per session, as designed. One trade ended at the
trailing stop (a winner), one at the initial stop below the session open
(a loser), and two at the 300-bar time stop (one winner, one loser).

## Honest limitations

The result is slightly negative, and it is submitted as reproducibility
evidence, not as a profitability claim in either direction. The catalog is
a seeded synthetic random walk with a slight upward drift
(`TestData.RandomWalkBars` draws each bar's drift from
`(random - 0.48) * price * 0.002`), which should flatter a long-only
breakout, yet the strategy still finished 44.97 USDT down — and
commissions alone were 50.20 USDT, so before fees it was roughly flat on
this input. The volume series is independent noise, so the volume
expansion gate filters random numbers here, and a synthetic series with
no intraday seasonality cannot validate the core premise at all: 01:00 and
15:00 UTC bars are drawn from the same distribution, so the time window
and once-per-session rules only ration the number of trades (four in seven
sessions) without any real session effect to exploit. Four trades is also
far too small a sample to judge the exit rules. What the run does
demonstrate is that the document validates with no warnings, the session
levels, time window, once-per-session latch, expansion gates, risk
sizing, session-open-anchored stop, target, ATR trail and time stop all
execute through the Engine, and the figures reproduce exactly on a rerun
— with 0.1% taker fees charged in full throughout. Judging whether
session timing has an edge needs real market data with genuine intraday
structure over a much longer window, which is deliberately not claimed
here. Do not trade this document with real funds on the basis of this
synthetic run.
