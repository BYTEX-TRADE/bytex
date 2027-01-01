# Supertrend with OBV flow confirmation

A JSON strategy-document entry for the community strategy track.

## Idea

Supertrend flips on price alone; in a thin book that flip can be one print. Requiring OBV slope over 20 bars to be positive means volume has actually been accumulating into the move, and the stochastic cap refuses entries that are already stretched. A 30-bar hold variant traded once on this sample (+429.65 USDT, 1 position) — too little evidence to submit, so the 10-bar version is the entry and its result is reported below.

- **Entry:** Supertrend(10, x3) direction up AND OBV slope(20) above 0 AND stochastic %K(14) below 80, held 10 consecutive bars.
- **Exit:** Supertrend direction flips down.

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
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/vunguyet-supertrend-obv-flow/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vunguyet-supertrend-obv-flow/strategy.json
cd examples/community/vunguyet-supertrend-obv-flow
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue; default
simulator fees/fills. The generated `catalog/` and `reports/` directories
are not committed.

## Result (result.json)

5,000 bars, 2025-01-01 to 2025-01-04 (synthetic):

| Figure | Value |
|---|---|
| Orders / positions | 40 / 20 (20 closed, 0 open) |
| Win rate | 30.0% (6 winners, 14 losers) |
| Ending balance | 999,322.93 USDT (-677.07, -0.07%) |
| Fees | 4,001.69 USDT |
| Max drawdown | 2,920.19 USDT (0.29%) |

Honest caveat: this is a seeded synthetic random walk, not market data.
The figures prove the document validates, trades exactly as the gates
describe, and what simulator fees do to this logic at 1-minute frequency —
they say nothing about live profitability, and the result is reported as
run, not tuned until it turned positive.

AI assistance: this entry was prepared with AI assistance and verified by
running the validator and backtest above; figures are the engine's own
output.
