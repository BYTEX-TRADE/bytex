# Ichimoku cloud breakout

A JSON strategy-document entry for the community strategy track.

## Idea

Ichimoku is a regime filter first and a signal second: above the cloud the market has already accepted higher prices over the span-B window, and conversion above base says short-term momentum agrees. The 30-bar persistence hold exists because one-minute cloud pokes are mostly noise — without it the same document churned 77 positions and paid over 15,000 USDT in simulator fees on this sample.

- **Entry:** close (SMA-1) above cloud top AND conversion line (9) above base line (26), both held 30 consecutive bars.
- **Exit:** close below cloud bottom, or conversion crosses under base — regime broken, not a fixed stop.

- **Sizing:** 10% of balance per position, hard ceiling 25% of balance,
  long only, one position at a time (`onlyWhenFlat`).

Market: SIM BTC/USDT, 1-minute bars. All thresholds are document parameters
where the node catalog allows parameterisation.

## Reproduce

Engine commit: `a0e400c` (main at submission). Data is the engine's seeded
synthetic catalog — no external data, same bars on every machine
(`TestData.RandomWalkBars`, seed 7, start price 50,000).

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/vunguyet-ichimoku-cloud-breakout/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vunguyet-ichimoku-cloud-breakout/strategy.json
cd examples/community/vunguyet-ichimoku-cloud-breakout
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue; default
simulator fees/fills. The generated `catalog/` and `reports/` directories
are not committed.

## Result (result.json)

5,000 bars, 2025-01-01 to 2025-01-04 (synthetic):

| Figure | Value |
|---|---|
| Orders / positions | 56 / 27 (27 closed, 0 open) |
| Win rate | 18.5% (5 winners, 22 losers) |
| Ending balance | 996,165.58 USDT (-3,834.42, -0.38%) |
| Fees | 5,389.96 USDT |
| Max drawdown | 3,983.94 USDT (0.40%) |

Honest caveat: this is a seeded synthetic random walk, not market data.
The figures prove the document validates, trades exactly as the gates
describe, and what simulator fees do to this logic at 1-minute frequency —
they say nothing about live profitability, and the result is reported as
run, not tuned until it turned positive.

AI assistance: this entry was prepared with AI assistance and verified by
running the validator and backtest above; figures are the engine's own
output.
