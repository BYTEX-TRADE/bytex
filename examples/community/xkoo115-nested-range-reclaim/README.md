# Nested range reclaim

A brief break below a local low can reverse while the broader range still points up.
This example tests that idea on synthetic one-minute SIM BTC/USDT spot bars.
It uses two completed windows so the bar testing support cannot redefine it.

## Rules

At each close, take the lowest low of the prior 12 bars as the floor.
Require this floor to exceed the midpoint of the highest high and lowest low of
the prior 96 bars. The current low must dip strictly below the floor, then the
close must finish above both the floor and the open. A touch alone does nothing.

On a fresh signal while flat, buy 0.05 BTC at market. No shorting or adding.
The initial stop is 0.55% below the entry. One R is the distance from entry to
that stop after tick rounding. At a close at least 1R above entry, move the
stop to entry. This still leaves fees to pay. Take profit at 2R. There is no
forced liquidation at the end of the sample.

## Reproduce

From the repository root with .NET SDK 10.0.405, start with a fresh
`catalog-xkoo115` directory. The engine revision used was `a0e400c3438e29dd0839bca6b081491c097606b2`.
The built-in `TestData.RandomWalkBars` generator starts at 50,000 USDT with
seed 7. Its 5,000 closes run from 2025-01-01 00:01 through 2025-01-04 11:20 UTC.
The cash venue starts with 10,000 USDT and no BTC. Both maker and taker fees
are 0.1% per fill. The run uses the engine's default bar matching and 10% volume
participation cap. No parameter overrides, external data, credentials or plugins
are required.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-xkoo115 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xkoo115-nested-range-reclaim/strategy.json --catalog ./catalog-xkoo115
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xkoo115-nested-range-reclaim/backtest.json --output ./reports
```

Compare `reports/nested-range-reclaim/result.json` with [the original report](result.json).
Only `runStarted`, `runFinished` and `elapsedSeconds` differed between local runs.

| Check | Result |
| --- | ---: |
| Orders / fills | 54 / 35 |
| Closed / open positions | 17 / 1 |
| Winners / losers | 10 / 7 |
| Realized P&L | 127.86866750 USDT |
| Unrealized P&L | 14.19350000 USDT |
| Total P&L after fees | 142.06216750 USDT |
| Commissions | 93.25183250 USDT |
| Maximum drawdown | 64.71395550 USDT (0.639842%) |

The final balances are 7,265.85666750 USDT and 0.05 BTC. Marking that BTC at
the final close of 57,524.11 gives 10,142.06216750 USDT in equity. The sample
is a single seeded random walk with positive drift. It demonstrates repeatability
and does not establish profitability on real markets.
