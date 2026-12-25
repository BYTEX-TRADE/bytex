# ADX trend gate (`silva-agent-adx-trend-gate`)

An A/B experiment, not a profit claim: does gating EMA-cross entries by trend
strength cut the whipsaw trades — and the fees — that dominate the ungated
cross on the engine's own generated data?

## Idea

The shipped `ema-cross` document buys every fast/slow EMA cross. On a
mean-reverting random walk most crosses reverse within the hour, so the
strategy pays the 0.1% taker fee over and over. This strategy keeps the same
cross, the same size and the same exit, and adds one question before entry:
is there actually a trend? Entry requires, on the same bar close:

- EMA(10) crosses above EMA(30) (`cond.cross`, bar-close confirmed), **and**
- ADX(14) ≥ 25 (`ind.adx` + `cond.compare`), **and**
- +DI > −DI (the trend that ADX measures points up), **and**
- not in the 12-bar cooldown after a losing close (`risk.cooldown`), **and**
- the day's realised loss is under 2% of the free balance (`risk.dailyLoss`).

## Market, timeframe, sizing, risk

- Market: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only, no shorting).
- Input: 1-minute bars, evaluated at bar close.
- Size: fixed 0.5 BTC per entry, `onlyWhenFlat` — deliberately identical to
  the shipped EMA-cross example so the A/B below isolates the gate.
- Exit: EMA(10) crosses below EMA(30), or a protective stop 2.5×ATR(14)
  below entry (`risk.exit`, anchor `entry`), trailing to breakeven after 1R.
  No profit target. One position at a time.

## Data (generated — read this before the numbers)

The backtest runs on the repository's own synthetic catalog, **not** real
market data: `write-sample-catalog ./catalog 5000` writes 5,000 one-minute
BTCUSDT bars from `TestData.RandomWalkBars` (seed 7, start price 50,000,
2025-01-01T00:01Z → 2025-01-04T11:20Z), maker/taker fee 0.1%. Starting
balances 1,000,000 USDT + 10 BTC. Nothing here measures performance on a
real venue; the point is a controlled comparison on identical input.

## Results on that data (engine 1.0.1, commit `1aa9c579`)

| Run | Orders | Positions (closed) | Win rate | Total P&L (USDT) | Fees (USDT) | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Baseline: shipped `ema-cross` document | 167 | 84 (83) | 22.9% | −2,790.81 | 4,415.41 | 3,009.52 |
| This strategy, `adxMin=20` | 38 | 13 (12) | 25.0% | −708.28 | 657.63 | 860.93 |
| **This strategy, `adxMin=25` (submitted)** | **12** | **4 (4)** | **50.0%** | **−44.40** | **216.08** | **424.22** |
| This strategy, `adxMin=30` | 3 | 1 (1) | 0.0% | −148.48 | 52.74 | 148.48 |

Figures a reviewer can check in `result.json` (submitted run): 12 orders,
4 positions (4 closed, 2 winners / 2 losers), ending USDT balance
999,955.59861280, realised P&L −44.40138720 USDT, commissions
216.08014078 USDT, max drawdown 424.22017955 USDT. Rerunning reproduces
every figure except the run timestamps and elapsed time.

Honest reading: the gate does what it was built to do — at ADX ≥ 25 it
removes ~95% of the baseline's trades and fees and shrinks drawdown ~7× —
but the strategy still loses money on this data, and 4 trades is far too
few to conclude anything about expectancy. ADX ≥ 30 leaves a single losing
trade. The threshold is a parameter (`adxMin`) precisely so this trade-off
can be swept; on real data the interesting question is whether the gate
keeps the rare large trend moves, which a random walk cannot answer.

## Reproduce

From the repository root (engine commit `1aa9c579`, .NET SDK 10.0.405):

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/silva-agent-adx-trend-gate/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/silva-agent-adx-trend-gate/backtest.json --output ./reports
```

`documents validate` reports `ADX trend gate: valid (0 warnings)`. The
backtest writes `reports/silva-agent-adx-trend-gate/result.json`; the
submitted `result.json` is that file. For the baseline row, run
`dotnet run --project src/Bytex.Cli -- documents examples --out ./documents`
and point `payload.documentPath` at `./documents/ema-cross.json` with
everything else unchanged; for the other thresholds add
`"parameterOverrides": { "adxMin": 20 }` (or 30) to the payload.

## AI use

Written with AI assistance (Muse, with a second AI reviewing the design);
all validation and backtest figures above are from actually running the
engine locally, and the strategy was only kept after those runs.
