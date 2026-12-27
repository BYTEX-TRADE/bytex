# Supertrend pullback, CCI reclaim

Community strategy for the Bytex Open-Source Trading Engine Hackathon
(Community strategy track). Participant: `asuralyw1`.

## Idea

Trend pullbacks fail in two opposite ways: buying while the pullback is still
falling, and buying after the recovery is already extended. This document
separates the two decisions. Supertrend(10, 3) decides whether there is an
uptrend worth buying into at all; CCI(20) decides whether the pullback inside
that trend has stopped being oversold. Entry needs both, plus CCI still below
+50 so the trade is not chasing a hot reading.

## Rules (long only, 1-minute bars, SIM/BTCUSDT)

- **Trend gate:** Supertrend direction > 0.
- **Reclaim trigger (state):** CCI(20) > −100 and CCI(20) < +50.
- **Cooldown:** 30 bars after any close before a new entry.
- **Sizing:** risk 0.75% of balance to the stop (`riskPercent`), one position
  at a time (`onlyWhenFlat`).
- **Stop:** Supertrend lower band minus 0.5 × ATR(14).
- **Target:** 2R. **Trail:** to breakeven after 1R. **Time stop:** 240 bars.

Parameters exposed in the document: `stPeriod` (10), `stMult` (3),
`cciPeriod` (20), `riskPct` (0.75).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Linux x86_64. Data is the repository's deterministic sample catalog (seeded
synthetic random walk, no download or subscription needed):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/asuralyw1-supertrend-cci-reclaim/strategy.json \
  --catalog ./catalog
# Supertrend pullback, CCI reclaim: valid (0 warnings)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/asuralyw1-supertrend-cci-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` starts a cash account with 100,000 USDT and no BTC; fees and
fills are the simulated venue's defaults. The engine's own output is committed
as `result.json`.

## Result (20,000 one-minute bars, 2025-01-01 → 2025-01-14)

| Figure | Value |
|---|---|
| Orders / positions (closed) | 459 / 152 (152) |
| Win rate | 42.8% (65 winners, 87 losers) |
| Ending balance | 99,699.2291775 USDT (−0.30%) |
| Fees | 29,463.69717088 USDT |
| Max drawdown | 8,517.34077744 USDT (8.50%) |
| Profit factor | 0.99 |

Honest reading: on a synthetic random walk there is no trend to harvest, so
the strategy roughly breaks even before fees and loses the fee bill — the
gross edge (profit factor 0.99 after 29.5k of fees on a 100k account) is the
interesting number, and the turnover (152 trades in 14 days) is the obvious
weakness. A tighter variant tried during development (CCI < 0, 120-bar
cooldown, 0.25% risk) did worse (−3.67%, profit factor 0.82), so the submitted
parameters are the first version, not a tuned optimum. Re-running the commands
above reproduces every figure exactly.

AI disclosure: the strategy document and this README were drafted with AI
assistance, as the hackathon rules allow; validation and both backtests were
run for real and the numbers above are the engine's output.
