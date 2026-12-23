# DEMA trend ride — skydropz32

Long-only trend following on BTCUSDT 4-hour bars, as a version 2 strategy
document (`strategy.json`). No engine code changes.

## Idea

A plain EMA cross whipsaws in sideways markets. This strategy adds two
guards: the fast line is a DEMA (double exponential moving average, less lag
than an EMA of the same period), and the slow SMA must itself be rising, so
crosses that happen while the trend line is still falling are ignored.

## Rules

- **Entry (long only, one position at a time):** DEMA(20) crosses above
  SMA(50) on a 4-hour bar close, and SMA(50) is higher than it was 10 bars
  ago (`ind.slope` lookback 10 > 0). No entry for 12 bars after a losing
  position closes (`risk.cooldown`).
- **Sizing:** risk 1% of balance to the stop (`riskPercent`), capped at 25%
  of balance notional.
- **Exit (`risk.exit`):** stop 3 × ATR(14) below entry, target 3R, stop
  trails to breakeven after +1R, time stop after 120 bars (20 days).

Parameters (`demaPeriod`, `smaPeriod`, `slopeLookback`, `atrMult`,
`targetR`, `riskPct`) are document parameters and can be overridden in the
backtest configuration.

## Data

Binance spot BTCUSDT 4-hour klines, 2024-01-01 00:00 UTC to 2026-11-30
20:00 UTC (6,390 bars), fetched from the public `data-api.binance.vision`
klines endpoint. The CSV used for the reported run has SHA-256
`23fcf9ab828b1fd91237376082569ee69ed9799faa2d3591195d61e1ac8f38d0`
(columns `timestamp,open,high,low,close,volume`, unix_ms). The data file
itself is not committed; fetch it with any Binance klines client, e.g.
repeated `GET https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=4h&startTime=...&limit=1000`
pages, keeping bars with open time before 2026-12-01 00:00 UTC.

The backtest runs on the simulated `SIM` venue (the sample instrument from
`write-sample-catalog`, maker/taker fee 0.1% — the same as Binance spot's
standard fee) because instrument definitions could not be fetched from
Binance in my region (HTTP 451). Prices are real Binance bars; fills are
simulated by the engine.

## Reproduce

Engine commit `1aa9c57` (Engine 1.0.1), .NET SDK 10.0.405, Ubuntu 24.04.5.

```sh
# from the repository root, with btcusdt-4h.csv in the working directory
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 1
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/skydropz32-dema-trend-ride/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/skydropz32-dema-trend-ride/backtest.json \
  --output ./reports
```

`documents validate` reports: `DEMA trend ride: valid (0 warnings)`.

## Result (real engine output, `result.json`)

Starting balance 100,000 USDT, 0.1% taker fee, period above.

| Metric | Value |
| --- | ---: |
| Orders | 58 |
| Positions (closed / open) | 19 (19 / 0) |
| Win rate | 42.1% (8 winners, 11 losers) |
| Final USDT | 111,005.92 |
| PnL | +11,005.92 USDT (+11.01%) |
| Fees | 959.09 USDT |
| Max drawdown | 3,179.01 USDT (2.81%) |
| Profit factor | 2.28 |
| Sharpe / Sortino | 0.88 / 1.60 |
| Expectancy | 579.26 USDT |

## Neighbouring parameters (honest sensitivity)

One-parameter changes via `parameterOverrides`, same data and fees:

| Change | Positions | PnL (USDT) | Profit factor |
| --- | ---: | ---: | ---: |
| demaPeriod 14 | 20 | +14,647.32 | 2.69 |
| demaPeriod 26 | 15 | +10,539.23 | 2.64 |
| smaPeriod 40 | 20 | -1,182.50 | 0.88 |
| smaPeriod 60 | 17 | -4,127.72 | 0.56 |
| atrMult 2 | 21 | +5,127.80 | 1.71 |
| atrMult 4 | 18 | +12,533.37 | 2.17 |
| targetR 2 | 20 | +6,093.71 | 1.73 |
| targetR 4 | 19 | +17,278.02 | 2.92 |

The edge is **not** robust to the SMA period: 40 and 60 both lose money on
this window, so treat the headline figure as one window's result, not proof
of a durable edge. 19 trades over three years is a small sample.

## AI disclosure

Strategy document, README and analysis were prepared with AI assistance
(Muse); the document was validated and every number above is real engine
output from the commands shown, checked against the run summary.
