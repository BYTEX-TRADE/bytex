# Chop-only VWAP band reclaim (MFI-gated)

**TL;DR** — Long-only mean reversion on BTC/USDT 5m that buys only when
price reclaims the daily VWAP lower band *while the market is chopping*
(ADX < 20) *and the stretch was sold into* (MFI < 25, volume-weighted —
not RSI). Over Sep–Nov 2026 (26,208 bars) it traded 6 times:
**+326.27 USDT (+0.33%), profit factor 3.52, max drawdown 0.15%**,
fully deterministic and reproducible from `backtest.json`. Six trades is
a small, in-sample sample — the caveats below are part of the submission,
not fine print.

Long-only intraday mean reversion on BTC/USDT spot, 5-minute bars,
expressed as a version 2 strategy document (`strategy.json`, built-in
nodes only).

**The submission is `strategy.json` + `backtest.json` + `result.json` in
this directory.** The `benchmark/` subfolder holds a comparison run only
(see Benchmark below); rerunning `backtest.json` here reproduces the
figures in Results exactly.

## At a glance

Same data, same window, same 100,000 USDT start. The benchmark is the
shipped EMA-cross example (see Benchmark for the sizing caveat — this is
an activity/fee contrast, not an apples-to-apples return comparison).

| Metric | This strategy | Benchmark: shipped EMA-cross |
| --- | ---: | ---: |
| Positions | 6 (all closed) | 512 (511 closed, 1 open) |
| Win rate | 83.3% (5 W / 1 L) | 12.9% |
| PnL | **+326.27 USDT (+0.33%)** | −49,172.53 USDT (−49.17%) |
| Profit factor | **3.52** | 0.29 |
| Max drawdown | **154.42 USDT (0.15%)** | 50,100.82 USDT (49.90%) |
| Commissions | 300.83 USDT | 39,500.74 USDT |
| Expectancy / position | +54.38 USDT | −96.95 USDT |

The point of the contrast: an always-on trend rule churns 512 positions
and pays 39,500.74 USDT in fees on these bars, while the gated reclaim
waits for a specific, volume-backed stretch and trades six times.
Neither number is an edge claim.

## How it works

Three gates plus a session window must all hold on the entry bar. Any
single gate failing means no trade — the strategy is designed to be
inactive most of the time.

```mermaid
flowchart TD
    A["Bar closes back above daily VWAP lower band<br/>(VWAP − 2σ) — the reclaim"] --> B{"Gate 1 — Chop?<br/>ADX(14) < 20"}
    B -- "No: trending" --> X["No trade"]
    B -- Yes --> C{"Gate 2 — Sold into?<br/>MFI(14) < 25"}
    C -- "No: thin drift" --> X
    C -- Yes --> D{"Gate 3 — Session?<br/>01:00–22:00 UTC"}
    D -- "No: band meaningless<br/>or no time to revert" --> X
    D -- Yes --> E["Enter long<br/>risk 0.5% of balance,<br/>25% ceiling, one position"]
    E --> F{"Exit — first to trigger"}
    F --> G["Target: VWAP reached"]
    F --> H["Stop: 1.5 × ATR(14)<br/>below the band"]
    F --> I["Time stop: 36 bars (3 h)<br/>thesis failed, close"]
```

## Why these gates

When price stretches far below the daily VWAP and then reclaims the
lower band, the stretch was probably an overreaction — but only if the
market is chopping rather than trending. The distinguishing choices,
against the many VWAP/mean-reversion variants one could write, are:

- **Chop is a precondition, not a filter:** ADX(14) must be below 20, so
  the strategy is structurally inactive in a trend instead of merely
  damped.
- **MFI gate instead of RSI:** the oversold condition uses the Money
  Flow Index, which weights price moves by traded volume. A reclaim
  after a high-volume sell-off (capitulation into the band) is the event
  being faded; RSI treats a thin, low-volume drift below the band the
  same as a volume-backed washout, and the latter is the one with a
  reason to snap back to VWAP. MFI < 25 requires the stretch to have
  been sold into.
- **Session window 01:00–22:00 UTC:** the daily VWAP band is meaningless
  in the first hour after the reset, and a target at VWAP has no time to
  be reached in the last two hours, so entries are restricted to the
  part of the day where both the signal and the exit make sense.
- **Time stop (36 bars = 3 hours):** a reclaim that has not reverted
  within three hours is treated as a failed thesis and closed, rather
  than held into the next VWAP reset.

## How it differs

| | This strategy | Shipped EMA-cross | Shipped breakout-retest | Shipped support-bounce | Generic VWAP reclaim/fade |
| --- | --- | --- | --- | --- | --- |
| Mechanism | Fade a volume-backed stretch below VWAP band, chop only | Trend following on EMA cross | Range breakout, enter on retest | Buy a held range support | Reclaim/fade of VWAP or its band |
| Trend condition | ADX < 20 required (no trend) | Trend required | Breakout required | Range assumed | Usually none or an RSI/ADX filter |
| Oversold measure | MFI(14) < 25 (volume-weighted) | — | — | — | Usually RSI |
| Session restriction | 01:00–22:00 UTC | — | — | — | Usually none |
| Exit | Target at VWAP, 1.5×ATR stop, 36-bar time stop | Opposite cross | Structural stop/target | Structural stop/target | VWAP or band, rarely a time stop |
| Activity on this window | 6 positions in 3 months | 512 positions (benchmark/) | — | — | Typically far more frequent |

## Rules in full

### Entry (all must hold on the entry bar)

- **Reclaim:** the bar closes back above the daily VWAP lower band
  (VWAP − `bandK`·σ, default `bandK` = 2, deviation window `devWindow` =
  120 bars).
- **Chop gate:** ADX(14) < `adxMax` (default 20) — no strong trend to
  fight.
- **Oversold gate:** MFI(14) < `mfiMax` (default 25) — the stretch was
  sold into, volume-weighted.
- **Session window:** 01:00–22:00 UTC, avoiding the first hour after the
  daily VWAP reset (band is meaningless) and the last two hours (a
  target at VWAP has no time to be reached before the reset).

### Exit (first to trigger)

- Target at the VWAP itself (mean reversion complete).
- Stop `stopAtr` (default 1.5) × ATR(14) below the lower band.
- Time stop after `timeStopBars` (default 36 bars = 3 hours).

### Sizing and risk

Risk `riskPct` (default 0.5%) of balance per trade against the stop
distance, hard ceiling 25% of balance in one position
(`maxPercentOfBalance`), one position at a time (`onlyWhenFlat`), market
orders. Note the 25% ceiling binds in practice: stops sit close to
entry, so risk-based sizing wants a larger position than the ceiling
allows, and fees are therefore the dominant cost (see Results).

## Data

- Market: BTC/USDT spot (Binance), 5-minute bars, 2026-09-01T00:00Z to
  2026-12-01T00:00Z (26,208 bars).
- Source: Binance public klines, no API key. `api.binance.com` returned
  HTTP 451 from the author's location, so the public-data mirror
  `data-api.binance.vision` was used; the same endpoint serves the
  klines.
- CSV (`timestamp,open,high,low,close,volume`, unix_ms timestamps)
  SHA-256: `787d1b436d151f34221f348d5821926bbd48652dcb91e650a45ab5b6b32e6cc9`.
  The CSV is not redistributed here; regenerate it with the paginated
  request below (limit 1000, step 300000 ms from `startTime`):

```sh
curl "https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=5m&startTime=1788220800000&endTime=1796083199999&limit=1000"
```

## Reproduce it yourself

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`. From the
repository root, with the CSV saved as `btcusdt-5m.csv`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/abasri-vwap-band-reclaim/strategy.json

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --quote USDT
# From a geo-blocked location add: --base-url https://data-api.binance.vision

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-5m.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/abasri-vwap-band-reclaim/backtest.json \
  --output ./reports
```

`backtest.json`: cash account, starting balance 100,000 USDT, no
parameter overrides (document defaults), no seed (deterministic
engine). Fee/fill assumptions are the engine's defaults for the BINANCE
venue (taker/maker commissions as reported in the result; market entries
fill as taker, target exits as maker).

## Results in detail (from `result.json`, USDT)

- Period: 2026-09-01T00:00Z → 2026-11-30T23:55Z, 26,208 bars.
- Orders 18, fills 12, positions 6 (all closed, all long), win rate
  83.3% (5 winners, 1 loser), average duration 45m50s.
- Final account value **100,326.27 USDT** from 100,000.00 USDT
  (PnL **+326.27 USDT, +0.33%**, all realized).
- Max drawdown **154.42 USDT (0.15%)**, total commissions 300.83 USDT,
  profit factor 3.52, expectancy 54.38 USDT per position.
- Rerunning the same config reproduces every figure exactly (only the
  run timestamps and elapsed time in `result.json` differ).

## Benchmark (`benchmark/`, comparison only)

`benchmark/` contains the shipped EMA-cross example document
(`src/Bytex.Documents/Examples/ema-cross.json`, defaults fast=10,
slow=30, size=0.5 BTC) with only the instrument changed to BINANCE
BTCUSDT and the bar step to 5 minutes, run on the same data, window,
venue, and starting balance (100,000 USDT) via `benchmark/backtest.json`;
`benchmark/result.json` is the engine output of that run. It is **not**
part of the submission — the strategy to rerun is `backtest.json` in
this directory.

On this window the trend-following benchmark took 512 positions (511
closed, 1 open), win rate 12.9%, PnL −49,172.53 USDT (−49.17%), fees
39,500.74 USDT, max drawdown 49.90%. The sizing differs (fixed 0.5 BTC
vs risk-based with a 25% ceiling), so this is not an apples-to-apples
return comparison; it is included to show the activity and fee contrast
on the same bars: an always-on trend rule churns and pays fees, while
the gated reclaim trades six times. Neither number is an edge claim.

## Honest caveats — read before the numbers

Six trades over three months is a small sample, and the defaults were
chosen after a small parameter sweep on this same window (band width,
ADX/MFI gates, stop distance), so the +0.33% is in-sample and should
not be read as an edge claim. The sweep is documented rather than
hidden: looser gates trade far more often and lose — with `bandK`=1.5,
`adxMax`=25, `mfiMax`=35 the same window gives 46 positions and
−2,912.47 USDT (−2.91%), mostly fees. Parameters deliberately not
optimized further: session hours, time stop, deviation window, risk
percentage, and the 25% ceiling were set from the mechanism's logic
before the sweep and left alone. The contribution is the gated reclaim
mechanism as a runnable, reproducible document, with the fee
sensitivity documented rather than hidden.
