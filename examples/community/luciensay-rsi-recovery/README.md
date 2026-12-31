# RSI recovery with trend filter

Buys a pullback recovery only inside an uptrend, instead of buying every
oversold print. The idea: most RSI "oversold bounces" in a downtrend are
falling knives; requiring price above a slow EMA and RSI back in a neutral
band filters for recoveries that already have trend support.

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (sample catalog).
- Entry (all must hold for 10 consecutive bars): RSI(14) above 35 and below
  55, close above EMA(50). Long only, one position at a time, 0.1 BTC.
- Exit: 2xATR(14) stop from entry, 2R target, stop trails to breakeven after
  1R, 240-bar time stop.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lucien-rsi-recovery/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/lucien-rsi-recovery/backtest.json --output ./reports
```

The sample catalog is generated data (5,000 one-minute bars,
2025-01-01 to 2025-01-04), so this proves the document runs and the risk
rules fire; it is not evidence of live profitability.

## Result (result.json)

- Orders 12, positions 4 (all closed), win rate 50.0%
- USDT 1,000,000.00 -> 1,000,007.18, PnL +7.18 USDT, fees 41.01 USDT
- Max drawdown 36.18 USDT, profit factor 1.20

An earlier version without the RSI upper band and the 10-bar hold took 108
positions on the same data and lost 883 USDT to fees; the filters exist to
cut trade frequency, and the numbers above are reported as run, not tuned
further on this sample.

AI disclosure: strategy document and this README were drafted with AI
assistance; validation and backtest were run locally and the figures are
from that run.
