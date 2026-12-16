# VWAP discount CCI reversion

A JSON strategy-document entry for the community strategy track.

## Idea

Daily VWAP is where the day's volume actually traded; a close measurably below it with CCI oversold is a discount other participants have already paid more than. This buys that discount only after it persists 3 bars (a single wick below VWAP is not a discount, it is a print), and sells the reclaim.

- **Entry:** distance from VWAP below -0.3% AND CCI(20) below -100, held 3 consecutive bars.
- **Exit:** close back above VWAP (discount closed) or CCI above +100 (overshoot).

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
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/vunguyet-vwap-cci-reversion/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vunguyet-vwap-cci-reversion/strategy.json
cd examples/community/vunguyet-vwap-cci-reversion
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue; default
simulator fees/fills. The generated `catalog/` and `reports/` directories
are not committed.

## Result (result.json)

5,000 bars, 2025-01-01 to 2025-01-04 (synthetic):

| Figure | Value |
|---|---|
| Orders / positions | 28 / 14 (14 closed, 0 open) |
| Win rate | 21.4% (3 winners, 11 losers) |
| Ending balance | 998,036.45 USDT (-1,963.55, -0.20%) |
| Fees | 2,798.00 USDT |
| Max drawdown | 2,151.16 USDT (0.22%) |

Honest caveat: this is a seeded synthetic random walk, not market data.
The figures prove the document validates, trades exactly as the gates
describe, and what simulator fees do to this logic at 1-minute frequency —
they say nothing about live profitability, and the result is reported as
run, not tuned until it turned positive.

AI assistance: this entry was prepared with AI assistance and verified by
running the validator and backtest above; figures are the engine's own
output.
