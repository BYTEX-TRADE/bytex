# Donchian trend breakout (reworked entry)

Long-only Donchian channel breakout with an EMA(200) trend filter, as a
version 2 strategy document (`strategy.json`). No C# required.

**Concept swap, stated plainly:** this folder originally submitted an
RSI-dip mean-reversion document backtested on 5,000 synthetic 1-minute bars
(11 positions, −318.20 USDT). Reworked on real data, the RSI-dip concept
had no edge: baseline RSI(14)<38 above EMA(100) on BTCUSDT 4h 2023–2026 gave
44 positions, profit factor 0.67; the best of a 2,160-combination RSI grid
(reclaim entries, ATR stops, take-profits) reached only PF 1.10. Rather than
ship a tuned-to-noise dip, the entry was swapped in the same PR to a trend
breakout, which is where this market's edge actually was.

## Rules

- **Market / input:** BTC/USDT, 4-hour bars.
- **Entry:** close above the prior 30-bar Donchian high (`excludeCurrent`,
  so the current bar can break the channel) **and** close above EMA(200).
  Market buy, 10% of balance (`percentOfBalance`), only when flat.
- **Exit:** close below the prior 15-bar Donchian low. Market close.
- **Sizing / risk:** one position at a time, no leverage, no averaging down.
  The 15-bar channel exit is the stop; position size is capped at 10% of
  balance, which is what keeps drawdown near 3%.

Parameters (`entryPeriod`, `exitPeriod`, `trendEma`, `percentOfBalance`) are
document parameters and can be swept with `parameterOverrides`.

## Data

Real Binance spot BTCUSDT 4h klines, monthly archives from
data.binance.vision, 2023-01 to 2026-11: **8,580 bars**,
2023-01-01T00:00Z to 2026-11-30T20:00Z.
Merged CSV SHA-256:
`9c1915a82aab8d5f05c9a44e84d13ea3252548e29e3ccce3a73352a610180b13`
(columns `open_time_ms,open,high,low,close,volume`).

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Download the monthly zips
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip`
for 2023-01…2026-11, merge to the CSV above, then from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file BTCUSDT-4h-2023-2026.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms \
  --columns timestamp=open_time_ms,open=open,high=high,low=low,close=close,volume=volume
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/eogrdmin-ops-rsi-trend-dip/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/eogrdmin-ops-rsi-trend-dip/backtest.json --output ./reports
```

(The sample catalog step only provides the SIM instrument definition; the
backtest reads the imported real 4h bars. Starting balance 100,000 USDT,
SIM venue fees 0.1% taker.)

## Reported result (`result.json`, engine run)

- Orders 142, positions 71 (all closed), win rate 39.4%
- USDT: 100,000.00 → 110,053.30 (**+10.05%**), realized PnL +10,053.30,
  fees 1,532.21 USDT
- **Profit factor 1.74, max drawdown 2.89%**, Sharpe 0.73, Sortino 1.24,
  expectancy +141.60 USDT/position

## Robustness (independent Python replica, 0.1% fee/side, 10% sizing)

Neighbor table — every neighbor is profitable, so 30/15 is not a spike:

| entry \ exit | 10 | 15 | 20 |
|---|---|---|---|
| 20 | PF 1.55, 90 pos | PF 1.73, 77 pos | PF 1.93, 65 pos |
| 25 | PF 1.59, 84 pos | PF 1.72, 74 pos | PF 1.96, 62 pos |
| **30** | PF 1.64, 79 pos | **PF 1.70, 70 pos** | PF 1.97, 59 pos |
| 35 | PF 1.55, 76 pos | PF 1.72, 67 pos | PF 1.99, 57 pos |
| 40 | PF 1.57, 73 pos | PF 1.77, 64 pos | PF 2.05, 55 pos |

Walk-forward by calendar year (same fixed parameters, no refit):
2023 PF 1.64 (17 pos), 2024 PF 3.28 (19 pos), 2025 PF 1.31 (17 pos),
**2026 PF 0.69 (17 pos, −1.11%)** — the most recent year loses; stated
because it is the honest read. This is a trend system: it earns in trending
years and bleeds slowly in range years, and 2026 so far is the latter.

AI was used to write and test this entry; every number above was actually
run (engine `result.json` for the headline, replica script for neighbors).
