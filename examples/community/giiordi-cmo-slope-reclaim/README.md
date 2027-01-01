# CMO slope reclaim (giiordi)

Long-only pullback reclaim on SIM BTCUSDT, 1-minute bars, as a version 2
strategy document (`strategy.json`). No C# required.

## Idea

Momentum washouts inside a still-rising trend are bought only after the
washout has actually recovered, and the strategy is then forced to sit out
for a long cooldown so one regime cannot be churned bar after bar. The
cooldown is the point of the entry: an earlier version without it took 209
positions on the same data and paid 4,138 USDT in fees; with it, 31.

## Rules

- **Trend gate:** the percent slope of the 120-bar Hull moving average over
  8 bars must be above zero.
- **Recovery:** the 14-bar Chande Momentum Oscillator must sit above -25
  for five consecutive bars while still below +15 (recovered, not hot).
- **Risk gates:** no entry for 480 bars after any position closes; no entry
  once the day's realised loss reaches 1% of the free balance.
- **Entry:** market buy, only when flat, sized at 10% of the free USDT
  balance (hard ceiling 10%).
- **Exit:** stop 3 ATR(14) below entry, target 4R, stop trailed to breakeven
  after 1R, time stop after 720 bars.

## Backtest

Data is the repository's own seeded synthetic catalog, so anyone can
reproduce the exact figures without a data subscription: SIM BTCUSDT
1-minute bars from `write-sample-catalog`, 20,000 bars starting
2025-01-01T00:01Z (the generator in `examples/Bytex.Examples/TestData.cs`
uses seed 7 and a 50,000 start price). Starting balance 100,000 USDT, cash
account, instrument fees as defined by that sample instrument (0.1% maker
and taker). Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`,
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/Bytex.Examples -c Release
dotnet examples/Bytex.Examples/bin/Release/net10.0/Bytex.Examples.dll write-sample-catalog ./catalog 20000
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll documents validate \
  --document examples/community/giiordi-cmo-slope-reclaim/strategy.json --catalog ./catalog
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll backtest \
  --config examples/community/giiordi-cmo-slope-reclaim/backtest.json --output ./reports
```

`result.json` is the engine output of that run (`reports/giiordi-cmo-slope-reclaim/result.json`).
Figures a reviewer can check, all in USDT unless stated:

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars |
| Orders / positions | 93 / 31 (31 closed, 0 open) |
| Win rate | 48.4% (15 winners, 16 losers) |
| Ending balance | 101,527.78 (start 100,000.00) |
| Total PnL | +1,527.78 (+1.53%), all realised |
| Commissions | 627.11 |
| Max drawdown | 265.75 (0.26%) |
| Profit factor | 2.78 |

## Honest caveats

This is synthetic random-walk data with an upward drift, not market data:
the figures prove the document runs, validates with zero warnings, and is
reproducible — they are not evidence of an edge on a real venue. Parameters
were sanity-checked against this same series, so treat them as a starting
point for out-of-sample testing, not as tuned optima.
