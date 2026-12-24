# EMA reclaim with balance-capped sizing

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon
(Community strategy track). Author GitHub handle: `charry99`.
AI disclosure: drafted with AI assistance (Muse), checked and run by the
account owner before submission, per hackathon rules allowing AI tools.

## Idea

Slow trend following on hourly BTC/USDT (SIM venue in the backtest config; the bars are generated, see below) that trades rarely on purpose.
Most EMA-cross examples use fast periods and pay fees on every whipsaw.
This document uses EMA(24) over EMA(96) on 60-minute candles, sizes each
entry at 20% of free balance with a hard 20% ceiling, holds one long
position at a time, and exits only when the fast EMA crosses back below
the slow EMA. The edge claimed is fee avoidance and capped exposure,
not prediction.

- Market: `bx-market:v2/SIM/BTCUSDT`, 60-minute candles, long only.
- Entry: EMA(24) crosses above EMA(96) on a closed bar.
- Exit: EMA(24) crosses below EMA(96) (`act.close`).
- Sizing: `percentOfBalance` 20, `maxPercentOfBalance` 20.
- Risk: one position, 80% of balance always stays in cash, no leverage,
  no shorting, no averaging down. Worst case per trade is bounded by
  the 20% allocation; there is no intrabar stop in this document, which
  is its main known weakness in a gap/crash.

## Files

- `strategy.json` — Engine version 2 strategy document. Node types used
  are only those shown in the official strategy-document guide
  (`data.bars`, `ind.ema`, `cond.cross`, `act.order`, `act.close`).
- `backtest.json` — Engine backtest configuration (SIM venue, 100,000
  USDT starting balance, hourly BTCUSDT catalog series
  `bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider`).
- `result.json` — Engine result from the run below (2.3 MB, includes
  equity curve, orders, fills and positions).
- `generate_bars.py` + `instrument.json` — reproduce the catalog data.
- `sim.py` / `sim-results.json` — independent Python simulator of the
  same logic on synthetic data (see below).
- `test_sim.py` — shape/determinism tests for the document and simulator.

## Engine result (synthetic data, reproduced twice)

Run Dec 24, 2026 on Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data: 20,000 generated hourly bars, seed 20261224, start price 100,000,
timestamps from 2024-01-01T00:00:00Z (generator in `generate_bars.py`,
same regime-switching random walk as `sim.py`; bars.csv SHA-256
`80c89313974c5c4a9b395d9d67dcec72e4e201622180f33160492b3d028d44d2`).
Instrument maker/taker fee 0.10% (`instrument.json`). This is generated
data with positive-drift regimes, not market data; figures prove the
document runs and respects its rules, not expected returns.

| Figure (USDT) | Engine `result.json` |
| --- | ---: |
| Starting balance | 100,000.00 |
| Ending balance | 111,317.65 |
| PnL | +11,317.65 (+11.32%) |
| Orders / fills | 272 |
| Positions closed / open | 136 / 0 |
| Win rate | 24.3% (33 winners, 103 losers) |
| Commissions paid | 5,237.15 |
| Max drawdown | 15,129.96 (14.93%) |
| Profit factor | 1.25 |
| Sharpe / Sortino | 0.46 / 0.71 |

Cross-check: the independent simulator on the same seed produced the
same 136 closed trades and +16.26% after its extra 0.05% slippage per
side and next-open fills; the Engine fill/fee model differs, hence the
lower +11.32%. Rerunning the backtest reproduced every figure above
exactly (only run timestamps/elapsed differ in `result.json`).

## Reproduce

From a Bytex repo checkout with this directory at
`examples/community/charry99-ema-reclaim/` (.NET 10 SDK):

```sh
python3 examples/community/charry99-ema-reclaim/generate_bars.py bars.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/charry99-ema-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file bars.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/charry99-ema-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/charry99-ema-reclaim/backtest.json \
  --output ./reports
# Engine writes reports/ema-reclaim/result.json
```

Independent synthetic check (no Engine needed):

```sh
python3 sim.py          # writes sim-results.json
python3 -m pytest test_sim.py -q
```

## Synthetic simulator results (honest limits)

`sim.py` generates seeded regime-switching random-walk bars (20,000
hourly bars per seed, 8 seeds), fills at next bar open (no lookahead),
charges 0.10% fee + 0.05% slippage per side, starts at 100,000 USDT.

| Seed | PnL % | Trades | Win % | Profit factor | Max DD % |
| --- | ---: | ---: | ---: | ---: | ---: |
| 20261224 | +16.26 | 136 | 26.5 | 1.374 | 12.42 |
| 7 | +12.36 | 126 | 30.2 | 1.273 | 12.36 |
| 42 | +12.00 | 120 | 27.5 | 1.284 | 11.40 |
| 1234 | +6.08 | 132 | 26.5 | 1.153 | 8.14 |
| 999 | +27.02 | 123 | 38.2 | 1.861 | 8.55 |
| 31337 | -1.26 | 134 | 23.9 | 0.969 | 12.86 |
| 555 | +37.94 | 120 | 33.3 | 2.187 | 7.70 |
| 2026 | +17.78 | 144 | 26.4 | 1.306 | 9.25 |

These numbers are synthetic-data behaviour only. The generator has
positive-drift regimes, so buy-and-hold beats the strategy on the same
paths; the point is the document trades, caps exposure, and survives
fees across seeds (7 of 8 positive, worst seed -1.26%). Parameter
choice 24/96 was picked over 8/32, 12/48, 16/64, 32/128 on these same
synthetic seeds for lower trade count and drawdown; that is a
robustness preference, not market optimisation. No live-trading claim
is made. Do not trade real funds on this without independent testing.
