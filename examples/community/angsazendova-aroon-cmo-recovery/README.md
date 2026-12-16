# Aroon and dual-horizon CMO recovery

This long-only spot example trades a recovery in short-term directional
pressure, not a price breakout. Aroon measures how recently highs and lows
occurred; the Chande Momentum Oscillator (CMO) compares the magnitude of up and
down closes. The hypothesis is that a short pullback can end while the broader
upward pressure is still intact.

## Signal and risk

Evaluate only completed one-minute BTCUSDT bars on the simulated `SIM` venue.
Buy at market only when flat and all of these conditions hold:

1. The 25-bar Aroon oscillator (Aroon Up minus Aroon Down) is greater than 20
   for at least three consecutive closes.
2. The 21-bar CMO is above +10.
3. The 5-bar CMO crosses above the 21-bar CMO, rather than a fixed threshold.
4. The close exceeds the previous close, so rolling an old loss out of the fast
   window cannot trigger an entry on a down close alone.

The order is fixed at **0.05 BTC**, with no leverage, shorts or averaging in.
The stop is two ATR(14) below the fill price; the target is 1.5 times that
initial stop distance above the fill. There is no trailing stop. If neither
protective order fills, exit at market after 20 bars in the position. Fees and
execution can move the realized loss beyond the nominal stop distance.

## Reproduce

Use the engine at commit `a0e400c3438e29dd0839bca6b081491c097606b2` with
this submission and .NET SDK 10.0.405. Run from the repository root. Generate
the catalog only if it does not already exist; to generate it afresh, move the
old catalog aside first. No download, keys or paid data are needed.

```sh
dotnet build --configuration Release
dotnet run --project examples/Bytex.Examples --configuration Release --no-build -- \
  write-sample-catalog ./artifacts/aroon-cmo-catalog 5000
entry=examples/community/angsazendova-aroon-cmo-recovery
dotnet run --project src/Bytex.Cli --configuration Release --no-build -- \
  documents validate --document "$entry/strategy.json" --catalog ./artifacts/aroon-cmo-catalog
dotnet run --project src/Bytex.Cli --configuration Release --no-build -- \
  backtest --config "$entry/backtest.json" --output ./artifacts/aroon-cmo-reports
```

The sample generator uses `Random(7)` and an initial price of 50,000 USDT.
The run reads all 5,000 synthetic bars, from 2025-01-01 00:01 UTC through
2025-01-04 11:20 UTC. The cash account starts with 100,000 USDT and zero BTC.
The simulated spot instrument charges 0.10% on both maker and taker fills.
The matching engine walks the OHLC path, uses available-size fills with a
10% bar-volume cap, fills touched limits with probability one subject to
available volume, uses zero extra random slippage and zero modeled latency, and
has fill-model seed 41. There are no strategy parameter overrides.

The CLI writes `artifacts/aroon-cmo-reports/aroon-cmo-recovery/result.json`.
Compare it to the checked-in report below, excluding only wall-clock fields:

```bash
diff -u <(jq -S 'del(.runStarted,.runFinished,.elapsedSeconds)' "$entry/result.json") \
  <(jq -S 'del(.runStarted,.runFinished,.elapsedSeconds)' \
    artifacts/aroon-cmo-reports/aroon-cmo-recovery/result.json)
```

## Recorded result

| Metric | Value |
| --- | ---: |
| Orders submitted | 318 |
| Fills | 178 |
| Positions closed / still open | 89 / 0 |
| Ending cash balance | 99,747.14 USDT |
| Net P&L after fees | −252.86 USDT (−0.25%) |
| Fees | 472.07 USDT |
| Maximum drawdown | 257.01 USDT (0.257%) |

The run lost money after fees. This seeded random walk checks the graph and
execution path; it is not evidence of an edge on real market data.
