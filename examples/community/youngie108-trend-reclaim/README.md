# Trend reclaim (price back above EMA 50)

A long-only trend-reclaim strategy as a version 2 JSON strategy document. No C#.

## Idea

Most EMA examples trade a fast average crossing a slow one. This one trades a
different event: **price itself reclaiming the trend line**. When the close
crosses back above the 50-bar EMA after trading below it, buyers have taken the
trend back, and the strategy goes long once, with a fixed bracket around the
entry. It never averages down and never holds more than one position.

The document expresses "the close" as a 1-period EMA (the catalog's `ind.ema`
accepts period 1), so the `cond.cross` node fires exactly on the reclaim bar
close. That keeps the graph to built-in nodes only: `data.bars`, two `ind.ema`,
`cond.cross`, `act.order`, `risk.exit`.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (simulated venue, as in the shipped examples)
- Input: 1-minute bars, last price, provider source
- Evaluation: on bar close (the document default)

## Entry and exit

- **Entry:** close crosses above EMA(50) → market buy, only when flat.
- **Size:** 10% of the free quote balance (`percentOfBalance`).
- **Stop:** 1.5% below the fill.
- **Target:** 3% above the entry (2:1 reward to risk).
- **Time stop:** 240 bars (4 hours of 1-minute bars) — a reclaim that has not
  worked in 4 hours is treated as a failed reclaim.
- No trailing stop; the bracket is fixed so the backtest is easy to audit.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `trendPeriod` | 50 | Trend EMA length in bars |
| `balancePercent` | 10 | Position size, % of quote balance |
| `stopPercent` | 1.5 | Stop distance below the fill, % |
| `targetPercent` | 3 | Target distance above the entry, % |

## Run it

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/youngie108-trend-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/youngie108-trend-reclaim/backtest.json --output ./reports
```

The backtest config expects a local catalog at `./catalog` holding
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` bars, starting balances of
1,000,000 USDT and 10 BTC, and the parameter values above. The engine writes
`reports/<run-id>/result.json`; that file is submitted alongside this README as
`result.json`, and rerunning the config must reproduce its fills, final account
value (USDT) and maximum drawdown.

## Data provenance and recorded run

- Engine commit: `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (2026-12-20),
  .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.
- Data: synthetic catalog written by the examples project (no external data,
  nothing to redistribute):
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`
  → instrument `bx-market:v2/SIM/BTCUSDT`, 5,000 one-minute bars of
  `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`,
  period 2025-01-01T00:01Z → 2025-01-04T11:20Z.
- Validation: `documents validate` (with and without `--catalog ./catalog`)
  → `valid (0 warnings)`.
- Backtest result (`result.json`, run id `trend-reclaim-ema50`):
  5,000 iterations, 75 orders, 19 positions (18 closed, 1 open),
  win rate 50.0% (9 winners / 9 losers).
  USDT: start 1,000,000.00, end 906,892.62 (remainder held as BTC),
  PnL +7,711.50 (+0.77%), realized +7,684.14, fees 3,720.70,
  max drawdown 2,967.98 (0.30%), profit factor 2.99.
  BTC: start 10.00, end 11.752637 (open position).
  Currency/units: USDT and BTC as labelled; synthetic data, so figures
  demonstrate reproducibility, not market performance.
- AI disclosure: drafted with Muse (AI agent) on behalf of the account
  owner; validation and backtest were run and checked on the owner's machine.
