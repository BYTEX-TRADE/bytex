# Trend-dip rider

> **30-second review summary**
> - **What:** v2 JSON document buying pullbacks only inside a confirmed
>   uptrend (EMA 21>55 + ADX>28 + RSI reclaim 45); 2.0 ATR stop, 2R
>   target, +1.5R breakeven trail, 240-bar cooldown, `risk.dailyLoss`
>   account halt. Every threshold is a named parameter.
> - **Verified:** Engine 1.0.1 (commit `0cc833d`, 0 behind main),
>   `documents validate` valid / 0 warnings; baseline rerun reproduced
>   the original figures exactly.
> - **IS → OOS:** synthetic 1m (in-sample sweep) net +251.34 USDT,
>   30 trades; frozen Binance 2025 OOS — BTC 15m +332.07, BTC 1h
>   +175.75, ETH 15m zero-shot +390.02 (buy-and-hold -6.3% / -11.0%).
> - **Mechanism:** moving the breakeven trail +1R → +1.5R cut
>   fee-only breakeven exits 8 → 2 and raised target exits 12 → 17
>   on identical bars (exit table below).
> - **Reproduce:** exact commands + data hashes under "Reproduce the
>   backtest" below; losing variants reported throughout.

A JSON strategy document (Engine document format v2) that buys pullbacks
inside an established uptrend, and stays out otherwise. It is a
risk-bounded, fully parameterized document another developer can sweep —
not a claim of a live-market edge (see "Honest read" below).

Evidence layout, stated up front:

- **Synthetic 1m sample = in-sample.** The stop/trail pair was selected
  from a sensitivity sweep on these bars; treat it as a deterministic
  smoke test + sweep record, not as performance evidence.
- **Binance 2025 BTCUSDT + ETHUSDT = frozen out-of-sample.** Parameters
  were frozen before these runs; ETHUSDT was never used for any tuning
  decision (zero-shot second instrument). Losing variants are reported
  alongside winning ones everywhere.

## Idea

Most dip-buying rules fire in downtrends too. This one requires three
independent confirmations before it spends anything:

1. **Trend direction** — fast EMA (21) above slow EMA (55).
2. **Trend strength** — ADX(14) above 28, so the EMA alignment is a real
   trend and not two lines braiding sideways.
3. **Dip recovery trigger** — RSI(14) crossing back up through 45. The
   entry is the recovery, not the dip itself, so the strategy does not
   catch a falling knife bar by bar.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest
  (retarget by editing the one `marketKey` in `strategy.json`; frozen
  real-data retargets are reported below).
- Input: 1-minute candles, evaluated on bar close.

## Entry and exit

- Entry: market buy when all three conditions above hold on a bar close,
  only when flat, only after the cooldown has expired, and only while
  the daily-loss halt (below) is not tripped.
- Stop: 2.0 × ATR(14) below the fill price.
- Target: 2R (twice the entry-to-stop distance).
- Trail: stop moves to breakeven after +1.5R.
- Time stop: 480 bars.
- Cooldown: 240 bars after any close, so one trend leg is not re-bought
  repeatedly at rising prices.
- Daily-loss halt: `risk.dailyLoss`, limit 0.25% of free balance
  (`dailyLossPct`, unit `percentOfBalance`) — no new entries for the
  rest of the UTC day once realised loss reaches the limit. This is an
  account-level guardrail; it never tripped in any sample below
  (re-running with it added reproduced every figure exactly), so it is
  insurance, not a performance contributor. Runtime trigger test
  (temporary tightened limits, submitted parameter unchanged,
  validate 0 warnings): synthetic 1m with limit 0.005% of balance
  (50 USDT) tripped on 6 UTC days and blocked same-day re-entries —
  30 → 26 positions, net +251.34 → +273.98 (it blocked the second
  2025-01-09 loss of -102.46, and also blocked later winners on
  01-16/01-19; the net change is sample noise, the blocking is the
  point). On the losing BTC 15m time-rescaled variant with limit
  0.01% (100 USDT), the 2025-04-21 realised loss of -139.67 tripped
  the halt and blocked that day's second entry: 52 → 51 positions,
  net -1,796.88 → -2,096.27 — the blocked trade would have won
  +299.57. Both runs are in `sensitivity.json`
  (`synth-dl005`, `scaled-dl01`): the halt demonstrably intercepts
  entries after a breached day, for better and for worse, which is
  why the submitted 0.25% limit is set as tail insurance rather
  than an active filter.

Stop width and trail trigger were set from the sensitivity sweep below
(previous version: 1.5 ATR / +1R; both variants are in the table, along
with worse ones — the sweep is reported whole, not cherry-picked).

## Position sizing and risk rules — which limit actually binds

Sizing is `riskPercent` 0.1% of free balance per stop-out
(`riskPct`), with a hard ceiling of 2% of balance per order
(`maxPercentOfBalance`). Checking the fill log of every run below:
**the 2% notional cap binds on 100% of entries, in every sample.**
Every buy's estimated notional is ≈20,000 USDT (2% of the 1,000,000
starting balance; observed range 19,963–20,020 across all runs),
never the risk-percent size.

Why: risk sizing only binds when the stop distance exceeds
0.1% / 2% = 5% of price. Observed stop distances are far inside that:

| Sample | Median stop-exit loss | as % of 20k notional | Largest loss |
| --- | ---: | ---: | ---: |
| Synthetic 1m | 97.73 USDT | 0.49 % | -102.46 |
| Binance BTC 15m | 161.54 USDT | 0.81 % | -299.77 |
| Binance BTC 1h | 268.23 USDT | 1.34 % | -626.76 |
| Binance ETH 15m | 196.35 USDT | 0.98 % | -474.81 |

So in practice this document trades a fixed ~2%-of-balance notional
and risks ~0.01–0.06% of balance per trade, not the nominal 0.1%.
The 0.1% risk budget would only take over on a timeframe/instrument
where 2×ATR(14) exceeds 5% of price. Anyone sweeping `riskPct`
should know it is inert until that boundary; `maxPercentOfBalance`
is the operative size knob in these regimes. One position at a time
(`onlyWhenFlat` plus the entry/manage phases); max concurrent
positions observed: 1.

## Reproduce the backtest

Engine commit: `0cc833d` (main, 2026-12-24; documentation-only changes
since the `v1.0.1` tag, so the engine code is 1.0.1; re-verified
2026-12-25 against upstream main, 0 commits behind). .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64.

Synthetic data is the repository's own seeded catalog, so anyone can
regenerate the exact bars:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 30000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tcj3187-star-trend-dip-rider/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tcj3187-star-trend-dip-rider/backtest.json \
  --output ./reports
```

`documents validate` result: **valid, 0 warnings** (with `--catalog`,
re-run 2026-12-25, including the `risk.dailyLoss` node and every
retargeted variant below). Fee/fill assumptions are the engine
defaults recorded in `backtest.json` / `result.json` (`simulation:
bookDepth, partialFills`; `applied: partialFills`; instrument
maker/taker fee 0.1%); no parameter overrides, no extra seed.

### Reproduce the real-data runs

Data: Binance public klines, no auth, from
`https://data-api.binance.vision/api/v3/klines` with
`symbol=BTCUSDT|ETHUSDT`, `interval=15m|1h`,
`startTime=1735689600000` (2025-01-01T00:00Z),
`endTime=1767225600000` (2026-01-01T00:00Z, inclusive), `limit=1000`,
paginating `startTime` past the last returned bar. Write CSV with
header `timestamp,open,high,low,close,volume` (unix_ms, kline fields
0–5 verbatim). Resulting files: BTCUSDT 15m 35,041 bars, SHA-256
`ecd1f576efe7b29493c48d7e61f8d97cb2518ba165fcf16d546692ff75efbe08`;
BTCUSDT 1h 8,761 bars, SHA-256
`1a9ff6eb964bbcb171f9b90dbaba9a6a0c1695759f82411463f6d5f893fb7803`;
ETHUSDT 15m 35,041 bars, SHA-256
`385c438c35c07a6c7c8117dd83064c65a3584b9da9f3fd1837a47e23063b94e8`.

```sh
# instrument definition: mirror the SIM one (0.1% maker/taker fees),
# id bx-market:v2/BINANCE/BTCUSDT (resp. ETHUSDT), spot, tick 0.01
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  -p ./catalog-real -f ./BTCUSDT.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  -p ./catalog-real -f ./BTCUSDT-15m-2025.csv -k bars \
  -i bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_ms
# 1h: minute/60 series; ETH: ETHUSDT instrument + minute/15 series
```

Then retarget the document (`marketKey` →
`bx-market:v2/BINANCE/BTCUSDT`, candle `step` 15 or 60; ETH likewise),
point `backtest.json` venue/data at `BINANCE` / `./catalog-real` / the
matching candle series (starting balances unchanged:
1,000,000 USDT + 10 BTC), validate, and run `backtest` as above.

## Reported result — synthetic, in-sample (`result.json`, USDT)

30,000 one-minute bars, 2025-01-01T00:01Z → 2025-01-21T20:00Z,
starting balance 1,000,000 USDT + 10 BTC.

| Figure | Value |
| --- | --- |
| Orders | 90 |
| Positions (closed / open) | 30 / 0 |
| Win rate | 56.7 % (17 winners, 13 losers) |
| Ending USDT balance | 1,000,251.34 |
| Net PnL | +251.34 USDT (+0.03 %) |
| Gross PnL / commissions | +1,453.31 / -1,201.97 |
| Max drawdown | 355.24 USDT (0.04 %) |
| Sharpe | 1.88 (see note below) |
| Profit factor | 1.22 |
| Exposure (time in position) | 5.5 % |

Fees still consume most of the gross edge at 1-minute frequency
(commissions are 0.12 % of starting balance over 30 round trips). The
single biggest lever in this result is trading less often or on a
higher timeframe, not entry tuning — see the real-data runs below.

### Parameter sensitivity (same 30,000 synthetic bars, in-sample)

One parameter changed at a time from the previous submitted version
(ADX 28, ATR 1.5, trail +1R, cooldown 240), then the adopted
combination. Full machine-readable table: `sensitivity.json`.

| Variant | Positions | Win % | Net PnL (USDT) | Fees | Max DD |
| --- | ---: | ---: | ---: | ---: | ---: |
| Previous version (baseline) | 31 | 38.7 | -669.37 | 1,240.44 | 780.45 |
| ADX > 20 | 77 | 26.0 | -3,523.01 | 3,074.83 | 3,523.01 |
| ADX > 35 | 6 | 0.0 | -378.87 | 239.89 | 410.46 |
| Stop 1.0 ATR | 33 | 42.4 | -997.73 | 1,320.11 | 1,059.30 |
| Stop 2.0 ATR | 30 | 43.3 | -160.93 | 1,201.23 | 419.18 |
| Trail off | 31 | 54.8 | -339.08 | 1,241.09 | 636.61 |
| Trail +1.5R | 31 | 54.8 | -294.87 | 1,241.18 | 636.64 |
| Cooldown 1 bar | 47 | 36.2 | -1,272.16 | 1,879.87 | 1,343.24 |
| **Adopted: 2.0 ATR + trail +1.5R** | **30** | **56.7** | **+251.34** | **1,201.97** | **355.24** |

Read honestly: the ADX gate and cooldown clearly earn their keep
(removing either multiplies churn and loss). The stop/trail changes
help on this sample and on the real-data sample below, but with ~30
trades that is weak evidence, and the adopted pair was selected from
this sweep — treat it as a documented starting point for sweeping, not
as a fitted optimum. (Cooldown 0 is rejected by the validator:
`PARAM_OUT_OF_RANGE`, minimum 1 bar.)

### Ablation: what the filters buy

Same bars, same sizing/exits; only the entry gates differ (earlier
variant, 1.5 ATR exits).

| Variant | Positions | Net PnL |
| --- | ---: | ---: |
| No ADX gate, no cooldown | 112 | -1.58 % |
| ADX > 28 + 240-bar cooldown | 31 | -0.07 % |

The gates cut trade count by ~72 % and loss by ~1.5 pp on identical
data. That remains the core claim of this entry.

### Exit-reason distribution: old vs adopted (synthetic)

Breakeven exits are stop exits at the entry price; the engine reports
them as `stop`, identified here by fee-only loss (≈-40 USDT = 0.1%
commission on ~20k notional, both sides). Time-stop exits never fired
on synthetic bars.

| Exit | Old (1.5 ATR, +1R) count | Old PnL | Adopted (2.0 ATR, +1.5R) count | Adopted PnL |
| --- | ---: | ---: | ---: | ---: |
| Target (2R) | 12 | +578.53 | 17 | +1,389.45 |
| Stop | 11 | -930.16 | 11 | -1,076.22 |
| Breakeven trail | 8 | -317.74 | 2 | -61.89 |
| Time stop | 0 | 0 | 0 | 0 |
| **Net** | **31** | **-669.37** | **30** | **+251.34** |

The +1R trail was converting would-be target exits into fee-only
scratches (8 of 31 exits); moving it to +1.5R cut that to 2 and let
5 more trades reach target, at the cost of slightly larger average
stop losses (wider stop). That mechanism, not entry quality, is most
of the improvement — and it is exactly the kind of effect a ~30-trade
sample can overstate.

## Frozen out-of-sample: Binance 2025 (BTC + ETH)

Same frozen document, retargeted only. **Bar-count parameters were
not rescaled** in the headline runs: cooldown 240 bars = 2.5 days at
15m, 10 days at 1h; time stop 480 bars = 5 days at 15m, 20 days at
1h. These are stress tests of the 1m document on higher timeframes,
not tuned configurations — which is also why 1h produced only
9 trades in a year (10-day cooldown after every close, on top of
EMA/ADX/RSI gates on 1h bars). A time-rescaled 15m variant is
reported separately below and does worse.

| Run | Pos | Win % | Gross | Fees | Net (USDT) | Max DD | PF | Sharpe | Exposure |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Previous version, BTC 15m | 36 | 36.1 | +367.40 | -1,439.62 | -1,072.21 | 1,554.48 | 0.66 | -0.87 | — |
| Previous version, BTC 1h | 9 | 44.4 | +358.11 | -360.75 | -2.65 | 695.42 | 1.00 | -0.00 | — |
| **Adopted, BTC 15m** | **35** | **42.9** | **+1,734.02** | **-1,401.96** | **+332.07** | **1,636.74** | **1.10** | **0.20** | **3.3 %** |
| **Adopted, BTC 1h** | **9** | **44.4** | **+536.63** | **-360.88** | **+175.75** | **1,150.34** | **1.11** | **0.12** | **3.1 %** |
| **Adopted, ETH 15m (zero-shot)** | **39** | **35.9** | **+1,952.37** | **-1,562.34** | **+390.02** | **1,798.81** | **1.07** | **0.16** | **3.0 %** |
| Adopted, BTC 15m time-rescaled* | 52 | 36.5 | +281.82 | -2,078.70 | -1,796.88 | 1,930.09 | 0.67 | -1.03 | 2.5 % |

\* Time-rescaled = cooldown 16 bars (4h) and time stop 32 bars (8h),
matching the 1m document's 240min/480min wall-clock values; indicator
periods unchanged. It trades more (52 vs 35), hits the 8h time stop
12 times (+427.59 USDT combined), and loses overall: the long
unscaled cooldown is doing real work as a churn filter on 15m, and
"correcting" it to wall-clock parity destroys the result. Reported
because it is the obvious objection to the headline runs — and it
fails.

Benchmark: BTCUSDT buy-and-hold over the same window
(93,576.00 → 87,648.22) returned **-6.33 %**; ETHUSDT
(3,337.78 → 2,971.64) returned **-10.97 %**. The strategy was long
only ~3% of the time with ~2%-of-balance notional, so the honest
comparison is per-unit-notional: on a constant 20,000 USDT notional,
buy-and-hold would have lost -1,266.94 (BTC) / -2,193.91 (ETH),
versus the strategy's +332.07 / +390.02 net on the same notional
scale. That says the entry gates avoided a down year; it does not
say the strategy has positive expectancy — gross edge per trade is
small relative to the 0.1%-per-side fee, and every net figure here
is within noise of zero. Friction boundary, quantified: adopted
BTC 15m nets +332.07 over 35 trades = **+9.49 USDT per trade on
~20,000 notional ≈ 4.7 bps of round-trip headroom** — any extra
round-trip cost (spread, slippage, worse fills) above ~4.7 bps, or
a per-side fee above 0.124% instead of the assumed 0.1%
(0.1% × gross/fees = 0.1% × 1,734.02/1,401.96), flips that run
negative. ETH 15m headroom is similar (+10.00/trade ≈ 5.0 bps;
fee breakeven 0.125%/side); BTC 1h is wider (+19.53/trade ≈
9.8 bps; 0.149%/side) on only 9 trades. The OOS result therefore
survives the engine's fee assumption and little more — stated
plainly so nobody extrapolates it to a venue with worse friction.

Exit mix on real data (adopted): BTC 15m — 15 target (+3,696.11),
17 stop (-3,244.01), 3 breakeven (-120.04), 0 time-stop. BTC 1h —
4 target (+1,815.38), 5 stop (-1,639.63), 0 breakeven. ETH 15m —
14 target (+5,922.20), 23 stop (-5,452.13), 2 breakeven (-80.05).
The wider stop also widens real-data drawdown and largest loss
(BTC 1h largest loss -626.76 vs -480.03 for the previous version):
the improvement is not free.

### Sharpe note

Sharpe is computed by the engine over per-bar equity points.
Annualizing minute-level returns of a strategy that is flat ~95% of
the time inflates the magnitude (the previous version printed -6.40
on a -0.07 % result); with ~30 trades the figure is dominated by fee
drag, not return volatility. The real-data Sharpes (0.12–0.20) are
the more meaningful scale, and they are unremarkable. Read Sharpe
here as a sign indicator, not a comparable risk-adjusted score.

## Honest read

On the seeded synthetic sample the adopted parameters finish slightly
positive after fees, and the frozen document is also slightly
positive on a year of real Binance BTC 15m/1h and zero-shot ETH 15m
bars, in a down year for both assets — but every net figure is
within noise of zero (+0.03 % synthetic, +0.02–0.04 % real), trade
counts are small, the stop/trail pair was chosen from the in-sample
sweep, the 2% notional cap (not the 0.1% risk budget) is what
actually sizes every trade, and the time-rescaled variant loses
money. Nobody should read this as evidence of an edge on a live
venue. What is demonstrated: a valid v2 document including an
account-level daily-loss halt, deterministic reproduction from the
commands above (synthetic and real data), bounded risk (largest
observed loss 0.063 % of balance, at BTC 1h), an ablation showing
the entry gates cut churn and loss on identical data, a full
sensitivity table including the variants that lose, and frozen
out-of-sample runs on two instruments with a buy-and-hold benchmark.
Every threshold is a named parameter in `strategy.json` for sweeping.

AI tools were used to draft this strategy and README; every number
above is from actually running the commands shown and reading the
engine's `result.json` output.
