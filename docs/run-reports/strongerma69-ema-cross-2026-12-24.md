# Run report: EMA crossover example

Reporter: StrongerMa69
Date: 2026-12-24
Engine commit: 0cc833dadc17d5e616a2109f1c7f184541184ab8
Environment: Ubuntu 24.04, linux-x64, .NET SDK 10.0.100

## Commands

```sh
dotnet build examples/Bytex.Examples
dotnet run --no-build --project examples/Bytex.Examples -- backtest-ema-cross
```

Build result: succeeded, 0 warnings, 0 errors.
Run exit code: 0.

## Backtest output (summary)

```text
Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-04T11:20:00.0000000Z
Iterations:  5000 in 0.317s
Orders:      178   Positions: 86 (closed 86, open 0)
Win rate:    22.1 %   Winners: 19   Losers: 67   Avg duration: 00:35:41.8604651
[USDT] start 1,000,000.00  end 997,033.61810062  pnl -2,966.38189938 (-0.30%)
       realized -2,966.38189938  unrealized 0.00  fees 4,544.11309143
       max drawdown 3,103.47734354 (0.31%)  sharpe -12.98  sortino -11.02
       profit factor 0.48  expectancy -34.49
[BTC]  start 10.00  end 10.00  pnl 0.00
```

The example generates its own seeded market data and needs no venue
account. The negative result is expected on this synthetic series: 178
orders paid 4,544.11 USDT in commissions, which exceeds the gross trading
loss. No defects were observed; orders, partial fills, position closing at
the end of the run, and the summary report all behaved as documented.
