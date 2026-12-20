# Benchmark vs visible field patterns

Patterns read from public PRs/docs on 2026-12-20 (titles/READMEs only):

| Dimension | Quiet z-score snap-back (PR #2426) | Keltner + ROC breakout (PR #2129) | Regression pullback (PR #2256) | jin0502 (this entry) |
|---|---|---|---|---|
| Trigger family | Mean reversion, ADX<20 regime | Volatility-band breakout | Regression-channel dip | Range-midpoint reclaim |
| Data | Synthetic 20k-bar catalog | Real BTCUSDT 4h 2023-2026 | Real BTCUSDT 4h, checksummed | Real BTCUSDT 1h 2023-2025, checksummed (DATA_SHA256SUMS); synthetic 20k hourly secondary |
| Evidence | Engine validate + backtest | Engine validate + result.json | Engine validate + result.json | Engine validate valid (0 warnings) + result.json; simulator secondary |
| Risk rules | 0.8% stop / 1.2% target / cooldown | ATR stop, EMA-mid exit | 1 ATR stop, 1.5R, breakeven trail | 1.5% stop / 4.5% target / 120-bar time stop |
| Headline | +0.04%, PF 2.19 (synthetic) | +0.97%, PF 1.09 | +2.80%, PF 1.20 | +0.27666404704% real-data engine, PF 1.0025014996825126, 372 closed (synthetic +16.03% secondary, not the headline) |
| Disclosure | AI-assisted, stated | Participant named | AI disclosure stated | AI disclosure stated (README.md); entrant jin0502 |

Acceptance dimensions: originality (new trigger family vs the three),
reproducibility (real-data checksums in DATA_SHA256SUMS + seed/sim.py),
risk completeness (stop/target/time/size all stated), honesty (losing
regimes shown), format compliance (v2 document, community README file set
present in examples/community/jin0502-range-midpoint-reclaim/).

One named remaining improvement: add a downtrend defence (e.g. only
reclaim when price is above a slow EMA) — the simulator shows trend-down
blocks are where this entry loses, and the real-data engine headline
(ending 100276.66404704 USDT, PF 1.0025014996825126), not synthetic PnL,
is the entry headline.
