# Squeeze rebound (kxx115)

Original community strategy for the BYTEX Engine v2 strategy-document format.
It is not a parameter tweak of a shipped example: entry logic combines a
Bollinger-band volatility squeeze with a middle-band rebound and an RSI gate.

## Trading idea

- **Market / input:** `SIM/BTCUSDT`, 1-minute last-price bars.
- **Squeeze filter:** Bollinger Bands (20, ×2) width ratio
  `(upper-lower)/middle` must stay below `widthMax` (0.01) for 10
  consecutive bars — volatility has compressed.
- **Entry:** the close crosses back above the Bollinger middle band on a bar
  close, while RSI(14) is above 55 (momentum returning) and below 70
  (not already overbought). Market buy, fixed size 0.05 BTC, only when flat.
- **Exit / risk:** stop anchored at the lower band minus 0.5×ATR(14),
  target 2R, trail to breakeven after 1R, time stop after 240 bars.
  One position at a time (entry/manage phases).

## Reproduce the reported run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data is the Engine's own generated sample catalog (synthetic, no venue
account, no subscription): 5,000 one-minute SIM/BTCUSDT bars,
2025-01-01T00:01Z to 2025-01-04T11:20Z. Starting balances
1,000,000 USDT + 10 BTC, cash account, Engine default simulated fills/fees.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kxx115-squeeze-rebound/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kxx115-squeeze-rebound/backtest.json --output ./reports
```

The Engine writes `reports/kxx115-squeeze-rebound/result.json`; the copy
submitted here as `result.json` is that file, unedited.

## Reported figures (checkable in result.json, USDT unless noted)

| Figure | Value |
| --- | ---: |
| Iterations (bars) | 5,000 |
| Orders | 132 |
| Positions (closed / open) | 44 (44 / 0) |
| Win rate | 31.8% (14 winners / 30 losers) |
| Ending USDT balance | 999,822.639265 |
| Realized P&L | -177.360735 USDT (-0.018%) |
| Commissions | 234.773735 USDT |
| Max drawdown | 184.4132225 USDT (0.018%) |
| Ending BTC balance | 10.0 BTC |

Honest note: on this short synthetic series the strategy is roughly flat
before fees and slightly negative after them — the squeeze/rebound edge does
not cover taker commissions at 1-minute frequency. The submission is the
runnable, reproducible strategy and its real Engine result, not a profit
claim. Longer timeframes or maker fills are the obvious next experiments.
