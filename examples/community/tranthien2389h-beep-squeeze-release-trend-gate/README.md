# Squeeze release with trend gate (community strategy)

Long-only BTC/USDT, 1-hour bars. Idea: most breakouts fail because they fire in
already-expanded volatility. This document only enters when volatility was
compressed first, then releases in the direction of the prevailing trend.

## Rules

- **Compression:** Bollinger Bands (20, k=2) bandwidth z-score over 120 bars is
  below -0.5 — bandwidth is unusually narrow versus its own recent history.
- **Release:** close crosses above the Keltner Channel (20, k=1.5, ATR 10) upper
  band at bar close.
- **Trend gate:** ADX(14) +DI > -DI, so releases against the trend are skipped.
- **Cooldown:** no new entry for 24 bars after a losing position closes.
- **Sizing:** risk 0.5% of balance per trade (riskPercent), capped at 25% of
  balance notional, one position at a time, only when flat.
- **Exit:** stop under the 20-bar range low minus 1.5 x ATR(14) buffer (range low also feeds risk sizing), target 2R, trail to breakeven after
  +1R, 168-bar (7-day) time stop.

Parameters (`bbPeriod`, `widthZMax`, `atrMult`, `riskPct`) are exposed for
sweeps; defaults above were chosen a priori, not grid-searched.

## Reproduce

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`. .NET SDK 10.0.x
(`global.json` asks 10.0.100, latestFeature roll-forward).

```sh
# 1. validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tranthien2389h-beep-squeeze-release-trend-gate/strategy.json

# 2. catalog: sample instrument + real BTCUSDT 1h bars
#    (Binance public klines via data-api.binance.vision, 5,000 bars,
#     2026-06-05T02:00Z..2026-12-30T09:00Z, CSV sha256
#     98d918d56b950a76a74566081b269b426e5df5bdd2779fddca3f9099ad3cc185;
#     re-fetch with limit=1000 pages + endTime to rebuild btcusdt-1h.csv)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 100
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tranthien2389h-beep-squeeze-release-trend-gate/backtest.json \
  --output ./reports
```

Starting balance 100,000 USDT, SIM venue, engine default fee/fill model.
`result.json` in this folder is the engine output of exactly this run.
Honest result: the strategy lost money on this window (-2.24%); it validates,
trades and respects its risk rules end to end, but these defaults are not
profitable on Jun-Dec 2026 BTC 1h data.

| Figure | Value |
| --- | --- |
| Orders / positions | 85 / 27 closed (9 winners, 18 losers, win rate 33.3%) |
| Final balance (USDT) | 97,758.30 (start 100,000; PnL -2,241.70, fees 1,228.42) |
| Max drawdown | 4,640.32 USDT (4.58%); Sharpe -0.71, profit factor 0.74 |

AI assistance disclosure: document and README drafted with an AI assistant;
validation and backtest numbers are from actual engine runs (see result.json).
