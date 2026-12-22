# PSAR flip with CMO gate (axu8647)

Long-only trend following on BTCUSDT 4-hour bars, as a version 2 strategy
document (`strategy.json`). No C# required.

## Trading idea

Parabolic SAR flips are a clean trend-change signal but whipsaw badly in
sideways markets. This entry adds one momentum gate and one pause:

- **Entry:** the 4h close crosses above Parabolic SAR (step 0.02, maximum
  0.2) while the Chande Momentum Oscillator (14) is above +10, i.e. recent
  movement is genuinely one-sided, not just a SAR touch, **and** price is
  above its 200-bar EMA, so a long-only system only buys inside a long-term
  uptrend. A 3-bar cooldown after any close blocks immediate re-entry.
  (The EMA filter was added in a robustness revision; see below.)
- **Exit:** stop 2 ATR(14) below the SAR level at entry, target 3R, stop
  trails to breakeven after +1R. No time stop.
- **Sizing:** risk 0.5% of account equity per trade (`riskPercent`), sized
  from the distance to the stop. One position at a time (`onlyWhenFlat`).
- **Market / timeframe:** BTCUSDT spot, 4-hour candles, long only.

## Data

Binance spot BTCUSDT 4h klines from data.binance.vision monthly archives,
2025-01 through 2026-11 (4,194 bars, 2025-01-01 00:00 UTC to
2026-11-30 20:00 UTC). Merged CSV (`timestamp,open,high,low,close,volume`,
unix_ms) sha256:
`678549f929f395373db6dd5ba21294d64b3359449b381339e47efa72ea09431a`.
BTC fell from about 93.6k to about 59.6k over the window, so a long-only
trend system is fighting the period; figures below are reported as-is.

## Reproduce

Engine commit `9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.100.
From the repository root:

```bash
dotnet build
# download the 23 monthly archives and merge them into btcusdt-4h.csv
for y in 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -gt 202611 ] && continue
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-$y-$m.zip
done; done
# unzip and concatenate the CSVs in month order, keeping
# timestamp,open,high,low,close,volume (convert microsecond timestamps
# in later archives to milliseconds by dividing by 1000)

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 1
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/axu8647-psar-cmo-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/axu8647-psar-cmo-trend/backtest.json \
  --output ./reports
```

`write-sample-catalog` only creates the SIM BTCUSDT instrument definition;
the backtest reads the imported 4h series. Starting balance 100,000 USDT,
simulated venue default fees/fills, no parameter overrides, no seed (real
data, deterministic replay).

## Result (`result.json`)

| Figure | Value |
| --- | ---: |
| Positions (closed) | 16 (16) |
| Win rate | 18.8% (3 winners / 13 losers) |
| Ending balance | 96,925.44 USDT (start 100,000) |
| Realized P&L | -3,074.56 USDT (-3.07%) |
| Commissions | 632.64 USDT |
| Max drawdown | 7,197.44 USDT (7.01%) |
| Profit factor | 0.69 |

## Robustness / overfitting check

A reviewer asked whether this is overfit, so every number below was re-run
through the Engine (same data, fees and sizing; only the named change).
Diagnosis first, fix second, nothing cherry-picked:

**Parameter provenance.** SAR 0.02/0.2, CMO 14, ATR 14 and EMA 200 are
textbook defaults, not tuned values. The genuinely free choices are the
CMO threshold (+10), the 2-ATR stop offset, the 3R target, the 3-bar
cooldown and the 4h timeframe (the last one was picked after seeing 1h
results, which is a selection effect and is disclosed as such).

**Sensitivity (BTC 4h, full window, original document without EMA filter;
baseline -3.29%, 20 trades, PF 0.71).** Neighbours are mostly worse, which
means the shipped point sits near a local optimum on a very small sample
(20 trades) — fragile, even though the values themselves are defaults:
SAR step 0.01/0.015/0.03/0.04 -> -3.56/-6.45/-5.12/-8.26%; SAR max
0.1/0.3 -> -3.53/-3.29%; CMO period 7/10/21/28 -> -5.97/-5.96/+0.10/-4.07%
(the +0.10 at period 21 is one lucky trade, not adopted); ATR offset
0/1/3 -> -4.84/-9.89/-4.89%; CMO threshold -100 (no gate)/0/+20/+30 ->
-9.80/-4.62/-2.75/-5.74%; target 2R/4R -> -7.77/-3.92%; no breakeven
trail -> -3.74%; cooldown 6 -> -3.29% (identical). Risk % only scales
P&L (0.25% -> -1.62%, 1% -> -6.78%, same PF), as expected.

**In-sample / out-of-sample (BTC 4h).** 2025 only: -2.52% (12 trades).
2026 only (cold start, no warm-up): -0.23% (8 trades). Both halves lose
a little; there is no in-sample mirage collapsing out-of-sample, but
there is also no demonstrated edge on BTC in this window.

**Cross-asset (same parameters, ETH/SOL 4h, same window; CSV sha256
`f25fa7c8...` / `08840977...`).** ETH +2.77% (18 trades, PF 1.30),
SOL +0.26% (21 trades, PF 1.02). Removing the CMO gate or lowering its
threshold to 0 made both worse, which is why +10 is kept.

**Timeframe (BTC, same rules).** 1h -4.21% (61 trades, fees 3,991 USDT),
4h -3.29%, 12h +1.28% (5 trades), 24h +1.98% (3 trades). Slower bars
trade less and bleed less in fees; the 12h/24h samples are too small to
claim anything.

**Fix applied.** The one structural change is the EMA(200) trend filter
above — a long-only flip system should not buy below its long-term trend.
It was chosen on that logic, then measured, not tuned: BTC full window
-3.29% -> -3.07% (16 trades; max drawdown worsens to 7.01%), BTC 2025
-2.52% -> -3.37% (worse), BTC 2026 -0.23% -> +1.05% (4 trades),
ETH +2.77% -> +10.82% (11 trades, PF 3.50), SOL +0.26% -> +2.81%
(11 trades, PF 1.71), BTC 12h +1.28% -> +1.51%. Mixed on BTC, clearly
better cross-asset and out-of-sample, so it stays; the in-sample BTC
regression is reported, not hidden.

Honest read: this remains a small, checkable document with fee discipline,
not a claim of edge. On BTC over this downtrend window it loses slowly
with or without the filter; the robustness evidence is that defaults,
neighbours, halves and other assets behave consistently rather than one
tuned point carrying the result. AI tools were used to draft and run
this; every figure above comes from Engine runs, and the headline run is
recorded in `result.json`.
