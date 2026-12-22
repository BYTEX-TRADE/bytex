# Slope-gated stochastic turn

Long-only pullback entries on 1-minute BTCUSDT bars, written as a version 2
strategy document (`strategy.json`). No C# and no plugin nodes.

## The idea

Most pullback entries fail in two ways. The trend was never really there, or
the pullback kept falling after the entry. This strategy puts a gate on each
problem.

First, a 60-bar linear regression has to slope upward and fit the bars well
(r-squared above 0.35). A positive slope with a poor fit is mostly noise, so
the fit requirement does the real work here. Second, the entry waits for the
stochastic %K (14, smoothed 3) to cross back above %D while %K is still below
40. That cross is the pullback turning up. Buying while %K is still low keeps
the entry near the bottom of the pullback instead of chasing it after the
recovery.

## Rules

- Market: SIM BTCUSDT spot, 1-minute bars (`last` price, provider source).
- Entry, all on the same bar close: regression slope above 0, r-squared above
  0.35, %K crosses above %D, %K below 40, and the cooldown gate is open.
- Size: fixed 0.05 BTC per trade, one position at a time (`onlyWhenFlat`).
- Stop: 0.6% below the fill. Target: 1.2% above the entry, twice the stop
  distance. Time stop after 480 bars (8 hours) if neither level is reached.
- Cooldown: 60 bars after any close before the next entry can fire. Without
  it, one long pullback can trigger several near-identical entries.

Every number above is a document parameter, so a sweep can vary the lookback,
the r-squared floor, the %K ceiling, the size, and the stop and target
percents without editing the graph.

## Backtest

Data is the repository's own synthetic sample, because it is the one dataset
any reviewer can regenerate byte for byte. It is a seeded random walk, so the
result below shows the document runs and trades the way the rules say. It says
nothing about live markets, and the generator has a slight upward drift
(`random.NextDouble() - 0.48` in `TestData.RandomWalkBars`), which flatters
any long-only strategy. Read the figures with that in mind.

From the repository root, at commit `9a6856b11a0cf7aad80eb03e0866953200437563`
with .NET SDK 10.0.405:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dogsme-slope-gated-stoch-turn/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dogsme-slope-gated-stoch-turn/backtest.json --output ./reports
```

The catalog command writes the SIM BTCUSDT instrument and 20,000 one-minute
bars (seed 7, start price 50,000, from 2025-01-01T00:01Z). Maker and taker
fees on the sample instrument are both 0.1%. Starting balances are
1,000,000 USDT and 10 BTC, cash account, no parameter overrides.

The validator reports the document valid with 0 warnings. The backtest writes
`reports/dogsme-slope-gated-stoch-turn/result.json`; the copy submitted here
as `result.json` is that file. Running the backtest a second time reproduced
every figure below exactly.

Figures a reviewer can check in `result.json` (USDT unless stated):

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars |
| Orders | 209 |
| Positions | 69 closed, 0 open, all long |
| Win rate | 66.7% (46 winners, 23 losers) |
| Ending balance | 1,000,990.681991 |
| Realized PnL | +990.681991 (+0.10%) |
| Commissions | 479.161009 |
| Max drawdown | 82.097248 (0.01%) |
| Profit factor | 2.61 |
| Average position duration | about 2 h 42 min |

Fees took about a third of the gross profit, which is the honest headline of
this run: at 0.05 BTC a trade on 1-minute bars, the 0.1% taker fee on entry is
a real cost against a 1.2% target. A reviewer who wants a harder test should
point `backtest.json` at archived exchange bars and keep the same parameters.

## AI use

Yes. An AI assistant helped draft the document and this README. The strategy
was validated and backtested locally with the commands above, and the numbers
reported here come from that run.
