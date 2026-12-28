# Liquidity sweep reclaim (BTCUSDT 4h)

A long-only oversold-reclaim strategy document for the Bytex community
strategy track, submitted with the exact dataset, an independent Python
mirror of the document logic, and every figure needed to check the result
from this directory alone. The submission is the reproducible document and
its evidence — not a profit claim.

## Idea

Two triggers, one thesis: *forced selling that fails to follow through is
bought back*. Both require the close to stay above `0.97 × EMA(50)`, so the
strategy never catches a knife in a deep downtrend.

1. **Deep liquidity sweep.** The bar undercuts the prior 36-bar (6-day) low
   by at least `0.3 × ATR(14)` — deep enough that stops below the range were
   actually triggered — yet closes back above that low, in the upper half of
   its own range, with RSI(14) below 45 and rising, and ATR/close ≤ 2.5%.
   A shallow undercut is noise; the depth requirement is what separates a
   stop-run from an ordinary new low (see sensitivity below).
2. **RSI reclaim.** RSI(14) crosses back up through 30 while the trend
   guard holds — momentum exhaustion confirming itself.

This is neither a breakout (NR7 / Donchian / Keltner entries chase strength
upward), nor a band mean-reversion cross-back (z-score / Bollinger), nor a
trend pullback (EMA + RSI band). The core event is a *failed* downside
break that reclaims inside the same bar, sized by the depth of the sweep.

## Rules

| Part | Rule |
|---|---|
| Market / timeframe | BTCUSDT spot, 4h bars, long only, one position at a time |
| Sweep trigger | `low < prior36Low − 0.3·ATR`, `close > prior36Low`, close in upper half of bar range, RSI < 45 and rising, ATR/close ≤ 2.5% |
| RSI trigger | RSI(14) crosses up through 30 |
| Trend guard (both) | `close > 0.97 × EMA(50)` |
| Sizing | `riskPercent` 0.75% of balance to the stop, `maxPercentOfBalance` 50 |
| Stop | entry − 1.2 × ATR(14) (`risk.exit`, anchor `entry`) |
| Target | +2.5R |
| Trail | stop to breakeven after +1R (judged at bar close) |
| Time stop | 42 bars (7 days) |
| Cooldown | 6 bars after a losing exit (`risk.cooldown`) |

All thresholds are exposed as document parameters (`lookback`,
`sweepDepthAtr`, `rsiCap`, `emaFactor`, `atrPctCap`, `riskPct`,
`stopAtrMult`, `targetR`).

## Data

- Source: Binance public monthly spot klines
  (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`),
  2022-01 through 2026-11, every monthly zip verified against Binance's
  official `.CHECKSUM` SHA-256 (per-file record in `data/data-manifest.json`).
- Merged file: `data/BTCUSDT-4h-2022-01_2026-11.csv` — 10,770 bars,
  2022-01-01T00:00Z to 2026-11-30T20:00Z, no gaps,
  SHA-256 `6cac107a4852da8589670253ab0484e6fa6786bd8a7e9bed7009a6083bac2992`.
- The document names the `SIM/BTCUSDT` instrument (as the shipped examples
  do); the real Binance bars are imported into the catalog under that
  instrument for simulation. No subscription data, nothing to license.

## Reproduce

Engine (from the repository root, .NET 10 SDK):

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/<handle>-liquidity-sweep-reclaim/strategy.json

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/<handle>-liquidity-sweep-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/<handle>-liquidity-sweep-reclaim/data/BTCUSDT-4h-2022-01_2026-11.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/<handle>-liquidity-sweep-reclaim/backtest.json \
  --output ./reports
```

Independent mirror (no engine needed, Python 3 standard library only):

```sh
python3 verify.py   # rewrites result.json, trades.csv, equity.csv
```

`verify.py` re-implements the document logic from the raw CSV, including
the engine's indicator conventions (EMA seeded with the first close,
Wilder-style ATR and RSI). Its execution model is deliberately
conservative: signal at the bar close, entry at the next bar's open plus
2bp slippage, 0.10% fee per side, resting stop/target checked intrabar
with the stop filling first when both are touched in one bar, breakeven
trail judged at the bar close. Running it twice produces byte-identical
`result.json` / `trades.csv` / `equity.csv` (verified).

> Engine run (2026-12-28, .NET SDK 10.0.405, repo commit `0cc833d`):
> `documents validate` → `valid (0 warnings)` (with and without catalog);
> catalog import → 10,770 bars; engine backtest run twice with identical
> positions (positions.csv SHA-256 identical; result.json differs only in
> run timestamps/elapsed). Full logs in `engine-run/`. `result.json` is
> the engine result; `result-mirror.json` is the independent mirror.

## Results (Bytex engine, 100,000 USDT start)

Full sample, 2022-01 → 2026-11 (66 signals, 56 trades):

| Metric | Value |
|---|---|
| Net PnL | +26,419.74 USDT (+26.42%) |
| Max drawdown | 6.07% (7,835 USDT) |
| Win rate | 48.2% (27W / 29L) |
| Profit factor | 2.25 |
| Expectancy | +471.78 USDT/trade |
| Sharpe / Sortino (engine) | 1.07 / 2.26 |
| Fees paid | 6,089.88 USDT |
| Orders / positions | 168 / 56 (all closed) |

Independent Python mirror cross-check (same data/logic, conservative
fills: next-bar open +2bp slippage, stop-before-target): 56 trades,
+27.16%, max drawdown 6.06%, win rate 50.0%, PF 2.27. The engine and
mirror agree on trade count and headline figures within 0.74pp of
return; the small gap is fill modelling (simulated venue fills vs the
mirror's slippage/stop-first assumptions) and one trade flipping
win/loss classification. Engine figures above are authoritative.

By exit year — every year positive: 2022 +2,413 (7 trades), 2023 +16,450
(17), 2024 +6,140 (6), 2025 +314 (16), 2026 +1,846 (10).

Split sample (same parameters, fresh 100k each): 2022–2024 profit factor
4.69 (+25.00%, 30 trades, max drawdown 1.66%), 2025–2026 out-of-sample
profit factor **1.15** (+1.73%, 26 trades, max drawdown 6.06%). The edge is thinner in 2025–26 and this README does
not hide that; parameters were iterated with full-sample awareness, so
treat the split as indicative, not pristine.

Parameter sensitivity (full sample, one change at a time; full table in
`result.json`): lookback 30/42 → PF 1.93/2.24; sweep depth 0.25/0.35 ATR
→ 2.16/2.25; RSI cap 40/50 → 2.09/2.05; target 2.25R/2.75R → 2.04/2.01;
stop 1.1/1.3 ATR → 2.05/1.97; fee 0.15%/side → 2.06; slippage 5bp → 2.20.
No neighbouring setting collapses — the result sits on a plateau, not a
spike. Removing the sweep-depth requirement is the one change that breaks
it (the original shallow-sweep draft lost money), which is the point of
the strategy.

## Known weaknesses

- **BTC-specific.** The identical rules on ETHUSDT 4h (PF 0.64) and
  BNBUSDT 4h (PF 0.76) over the same period lose money; SOLUSDT is
  roughly flat on 5 trades. Do not port this document to another symbol
  and expect the same behaviour.
- **Regime-dependent.** 2025 was nearly flat (+314 USDT on 16 trades).
  In a persistent downtrend the trend guard reduces, but does not remove,
  repeated stop-outs.
- **Mirror ≠ engine (now measured).** Engine +26.42% vs mirror +27.16%;
  the mirror remains an independent logic check, engine figures rule.
- Past backtest performance is not a promise of future returns.

## Files

| File | Contents |
|---|---|
| `strategy.json` | Version 2 strategy document (33 nodes, 55 edges) |
| `backtest.json` | Runnable engine backtest configuration |
| `result.json` | Engine result (authoritative) |
| `result-mirror.json` | Mirror result: yearly, split sample, sensitivity |
| `instrument.json` | SIM BTCUSDT instrument definition for catalog import |
| `engine-run/` | Full engine logs: environment, build, EMA example, validate, catalog, two backtest runs, positions/fills |
| `run-report.md` | Run-report track write-up of the real engine run |
| `trades.csv` / `equity.csv` | Every trade and the 4h equity curve |
| `verify.py` | Independent Python mirror (stdlib only) |
| `data/` | Merged BTCUSDT 4h CSV + per-month checksum manifest |

AI assistance was used to build and verify this submission, as allowed by
the hackathon rules; every number above is real output from the included
data and scripts, reproducible with the commands shown.
GitHub: @lt520210 · Discord: pending verification
