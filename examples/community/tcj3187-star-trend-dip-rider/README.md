# Trend-dip rider

A JSON strategy document (Engine document format v2) that buys pullbacks
inside an established uptrend, and stays out otherwise. It is a
risk-bounded, fully parameterized document another developer can sweep —
not a claim of a live-market edge (see "Honest read" below).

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
  (retarget by editing the one `marketKey` in `strategy.json`; a real-data
  retarget is reported below).
- Input: 1-minute candles, evaluated on bar close.

## Entry and exit

- Entry: market buy when all three conditions above hold on a bar close,
  only when flat, and only after the cooldown has expired.
- Stop: 2.0 × ATR(14) below the fill price.
- Target: 2R (twice the entry-to-stop distance).
- Trail: stop moves to breakeven after +1.5R.
- Time stop: 480 bars.
- Cooldown: 240 bars after any close, so one trend leg is not re-bought
  repeatedly at rising prices.

Stop width and trail trigger were set from the sensitivity sweep below
(previous version: 1.5 ATR / +1R; both variants are in the table, along
with worse ones — the sweep is reported whole, not cherry-picked).

## Position sizing and risk rules

- Risk-based sizing: a stop-out is budgeted at 0.1% of the free USDT
  balance (`riskPercent`), with a hard ceiling of 2% of balance per
  order (`maxPercentOfBalance`). The ceiling matters: with a near stop,
  risk-percent sizing alone would stake far more than intended. In the
  reported run the 2% ceiling is what binds (see invariants below).
- One position at a time (`onlyWhenFlat` plus the entry/manage phases).

## Reproduce the backtest

Engine commit: `0cc833d` (main, 2026-12-24; documentation-only changes
since the `v1.0.1` tag, so the engine code is 1.0.1; re-verified
2026-12-25 against upstream main, 0 commits behind). .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64.

Data is the repository's own seeded synthetic catalog, so anyone can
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
re-run 2026-12-25). Fee/fill assumptions are the engine defaults recorded
in `backtest.json` / `result.json` (`simulation: bookDepth,
partialFills`; `applied: partialFills`; instrument maker/taker fee
0.1%); no parameter overrides, no extra seed.

## Reported result (`result.json`, USDT)

30,000 one-minute bars, 2025-01-01T00:01Z → 2025-01-21T20:00Z,
starting balance 1,000,000 USDT + 10 BTC.

| Figure | Value |
| --- | --- |
| Orders | 90 |
| Positions (closed / open) | 30 / 0 |
| Win rate | 56.7 % (17 winners, 13 losers) |
| Ending USDT balance | 1,000,251.34 |
| Net PnL | +251.34 USDT (+0.03 %) |
| Max drawdown | 355.24 USDT (0.04 %) |
| Sharpe | 1.88 (see note below) |
| Profit factor | 1.22 |

### Attribution: gross vs fees

| Component | USDT |
| --- | --- |
| Gross trading PnL (before commissions) | +1,453.31 |
| Commissions paid | -1,201.97 |
| **Net PnL** | **+251.34** |

Fees still consume most of the gross edge at 1-minute frequency
(commissions are 0.12 % of starting balance over 30 round trips). The
single biggest lever in this result is trading less often or on a
higher timeframe, not entry tuning — see the real-data runs below.

### Parameter sensitivity (same 30,000 synthetic bars)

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
| --- | --- | --- |
| No ADX gate, no cooldown | 112 | -1.58 % |
| ADX > 28 + 240-bar cooldown | 31 | -0.07 % |

The gates cut trade count by ~72 % and loss by ~1.5 pp on identical
data. That remains the core claim of this entry.

### Real-data check (Binance BTCUSDT, calendar 2025)

Same document retargeted (`marketKey` → `bx-market:v2/BINANCE/BTCUSDT`,
candle step 15 / 60), imported through the engine's own CSV catalog
import. Data: Binance public klines via `data-api.binance.vision`
(no auth), BTCUSDT 2025-01-01T00:00Z → 2026-01-01T00:00Z;
15m = 35,041 bars, SHA-256 of the CSV used
`ecd1f576efe7b29493c48d7e61f8d97cb2518ba165fcf16d546692ff75efbe08`;
1h = 8,761 bars, SHA-256
`1a9ff6eb964bbcb171f9b90dbaba9a6a0c1695759f82411463f6d5f893fb7803`.
Instrument definition mirrors the SIM one (0.1% maker/taker fees);
starting balances unchanged. Bar-count parameters (cooldown 240,
time stop 480) were **not** rescaled, so at 1h the cooldown is
10 days — this is a robustness check, not a tuned configuration.

| Run | Positions | Win % | Net PnL (USDT) | Fees | Max DD |
| --- | ---: | ---: | ---: | ---: | ---: |
| Previous version, 15m | 36 | 36.1 | -1,072.21 | 1,439.62 | 1,554.48 |
| Previous version, 1h | 9 | 44.4 | -2.65 | 360.75 | 695.42 |
| Adopted (2.0 ATR +1.5R), 15m | 35 | 42.9 | +332.07 | 1,401.96 | 1,636.74 |
| Adopted (2.0 ATR +1.5R), 1h | 9 | 44.4 | +175.75 | 360.88 | 1,150.34 |

Reproduce: download klines from the public endpoint above
(`symbol=BTCUSDT&interval=15m|1h`, paginate `startTime`), write CSV
`timestamp,open,high,low,close,volume` (unix_ms), then
`catalog add-instrument` + `catalog import-csv --kind bars
--instrument bx-market:v2/BINANCE/BTCUSDT --candle-series
bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider
--timestamp-format unix_ms`, point `backtest.json` data/venue at that
catalog, and run `backtest` as above. Note the wider stop also widens
real-data drawdown and largest loss (-626.76 USDT at 1h vs -480.03
before): the improvement is not free.

### Risk invariants checked in `result.json`

| Invariant | Observed |
| --- | --- |
| Concurrent positions | 1 max (30 sequential long positions, 0 open at end) |
| Largest single loss | -102.46 USDT (0.010 % of starting balance) |
| Largest single win | +100.10 USDT |
| Average winner / loser | +81.73 / -87.55 USDT |
| Exit reasons | 13 stop, 17 target, 0 time-stop |
| Max drawdown | 355.24 USDT (0.04 %) |

### Sharpe note

Sharpe is computed by the engine over 30,000 one-minute equity points.
Annualizing minute-level returns of a strategy that is flat most of
the time inflates the magnitude (the previous version printed -6.40
on a -0.07 % result); with ~30 trades the figure is dominated by fee
drag, not return volatility. Read it as a sign indicator, not a
comparable risk-adjusted score.

## Honest read

On the seeded synthetic sample the adopted parameters finish slightly
positive after fees, and the same document is also slightly positive
on a year of real Binance 15m/1h bars — but every figure here is
within noise of zero (+0.03 % synthetic, +0.03 % / +0.02 % real), the
trade counts are small, and the stop/trail pair was chosen from the
sweep above. Nobody should read this as evidence of an edge on a live
venue. What is demonstrated: a valid v2 document, deterministic
reproduction from the commands above, bounded risk (largest loss
0.010 % of balance), an ablation showing the entry gates cut churn
and loss on identical data, and a full sensitivity table including
the variants that lose. Every threshold is a named parameter in
`strategy.json` for sweeping.

AI tools were used to draft this strategy and README; every number
above is from actually running the commands shown and reading the
engine's `result.json` output.
