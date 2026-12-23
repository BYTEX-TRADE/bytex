# ADX exhaustion pullback

A JSON strategy-document entry for the community strategy track.

## Idea

Chasing a strong trend at an overbought close pays the worst price for the
move. This strategy waits for the trend to prove itself and then cool off:

- **Trend gate:** ADX(14) above 30 with +DI above −DI — a strong uptrend,
  not just a rising price.
- **Pullback gate:** RSI(14) back inside 45–60 — momentum has cooled from
  exhaustion without breaking down.
- **Persistence:** both gates must hold for 10 consecutive 1-minute bars
  before entry, which filters one-bar flickers (without the hold, the same
  document traded 35 times on the sample data and lost to fees; with it, 2).
- **Exit:** RSI above 75 (exhaustion) or ADX below 20 (trend decayed).
- **Sizing:** 10% of balance per position, hard ceiling 25% of balance,
  long only, one position at a time (`onlyWhenFlat`).

Market: SIM BTC/USDT, 1-minute bars. All thresholds are document parameters.

## Reproduce

Engine commit: `a0e400c` (main at submission). Data is the engine's seeded
synthetic catalog — no external data, same bars on every machine
(`TestData.RandomWalkBars`, seed 7, start price 50,000).

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/vunguyet-adx-exhaustion-pullback/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vunguyet-adx-exhaustion-pullback/strategy.json
cd examples/community/vunguyet-adx-exhaustion-pullback
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue; default
simulator fees/fills. The generated `catalog/` and `reports/` directories
are not committed.

## Result (result.json)

5,000 bars, 2025-01-01 to 2025-01-04 (synthetic):

| Figure | Value |
|---|---|
| Orders / positions | 4 / 2 (both closed) |
| Win rate | 50% (1 winner, 1 loser) |
| Ending balance | 1,000,531.13 USDT (+531.13, +0.05%) |
| Fees | 400.95 USDT |
| Max drawdown | 369.27 USDT (0.04%) |

Honest caveat: two trades on synthetic data prove the document runs and the
gates behave as described — nothing about live profitability. The
persistence hold is the load-bearing choice; loosening it to 5 bars produced
6 trades and a loss on the same data, which is reported here rather than
tuned away.

AI assistance: this entry was prepared with AI assistance and verified by
running the validator and backtest above; figures are the engine's own
output.
