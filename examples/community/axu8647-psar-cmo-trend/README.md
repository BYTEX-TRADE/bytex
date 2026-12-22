# PSAR flip with CMO gate (axu8647)

Long-only trend following on BTCUSDT 4-hour bars, as a version 2 strategy
document (`strategy.json`). No C# required.

## Trading idea

Parabolic SAR flips are a clean trend-change signal but whipsaw badly in
sideways markets. This entry adds one momentum gate and one pause:

- **Entry:** the 4h close crosses above Parabolic SAR (step 0.02, maximum
  0.2) while the Chande Momentum Oscillator (14) is above +10, i.e. recent
  movement is genuinely one-sided, not just a SAR touch. A 3-bar cooldown
  after any close blocks immediate re-entry.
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
| Positions (closed) | 20 (20) |
| Win rate | 15.0% (3 winners / 17 losers) |
| Ending balance | 96,708.69 USDT (start 100,000) |
| Realized P&L | -3,291.31 USDT (-3.29%) |
| Commissions | 687.15 USDT |
| Max drawdown | 5,555.65 USDT (5.52%) |
| Profit factor | 0.71 |

Honest read: the CMO gate cuts the trade count a lot versus raw SAR flips
(on 1h bars the same idea took 134 trades and lost 34.8%, mostly fees), but
in a two-year downtrend a long-only flip system still bleeds slowly. The
value here is the small, checkable document and the fee discipline, not a
claim of edge. AI tools were used to draft and run this; every figure above
comes from the Engine run recorded in `result.json`.
