# Senja abstain pullback

Original community strategy for the BYTEX Engine, by GitHub `queenking69`.
Built solo under my direction with AI coding assistance; every figure below
comes from a run I executed locally and can be reproduced with the commands
in this file. Nothing here is financial advice, and the data is synthetic.

## Idea

Most pullback strategies keep buying every dip. This one is built around
abstaining: it only buys a pullback when the broader trend still agrees, and
it stands aside after every close and after a bad day.

- **Market / input:** SIM BTCUSDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (all must hold):** close above EMA(100) (uptrend), RSI(14) below 35
  (pulled back), cooldown gate open, daily-loss gate open, flat.
- **Sizing:** 5% of free USDT balance per entry, hard ceiling 10% of balance.
- **Exit:** stop 0.7% below fill, target 1.4% above fill (2:1), time stop
  after 240 bars. No trailing.
- **Abstain rules:** 60-bar cooldown after any close; no new entries once the
  day's realized loss reaches 1% of balance.

## Reproduce

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.100.
Data is the repository's seeded synthetic series (`TestData.RandomWalkBars`,
seed 7, start price 50,000, from 2025-01-01T00:00:00Z), generated locally —
no download, no subscription, nothing to redistribute.

From the repository root, with this directory copied to
`examples/community/queenking69-senja-abstain-pullback/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/queenking69-senja-abstain-pullback/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/queenking69-senja-abstain-pullback/strategy.json
cd examples/community/queenking69-senja-abstain-pullback
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT, no BTC. Fees and fills are the
simulated venue's defaults for the sample instrument (taker/maker 0.1%).

## Reported result (check these in `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-04T11:20Z (5,000 bars) |
| Orders / positions | 17 / 5 (5 closed, 0 open) |
| Win rate | 80.0% (4 winners, 1 loser) |
| Ending balance | 100,113.30505961 USDT (start 100,000) |
| Realized P&L | +113.30505961 USDT (+0.11%) |
| Fees paid | 50.18882325 USDT |
| Max drawdown | 80.71996081 USDT (0.08%) |
| Profit factor | 3.52 |

Currency and units: USDT throughout; quantities in BTC.

Honest caveats: five trades on synthetic data prove the document runs and
the gates fire, not that the edge is real. The abstain rules are the point —
on the same series the shipped EMA-cross example takes 86 positions and pays
4,544 USDT in fees; this strategy takes 5 positions and pays 50 USDT.
Rerunning the commands above reproduced every figure exactly.
