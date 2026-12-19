# Round-number reclaim

Long-only mean-reversion around round prices. Round levels (every 500 USDT
here) attract resting bids and stop clusters; when price dips to just above
one and momentum turns back up with volume behind it, the level has
"reclaimed" and the next move is more often away from the level than through
it. This strategy buys that reclaim instead of chasing breakouts.

- **Market / timeframe:** BTCUSDT spot (SIM instrument), 1-minute bars,
  evaluated on bar close. Long only, one position at a time.
- **Entry (all must hold on the same bar):**
  1. Close is above the nearest 500-USDT round level below it, but within
     0.6% of it (`level.round` + `ind.distance`).
  2. RSI(14) crosses back above 40 on that bar (`cond.cross`, bar-close
     confirmation) — momentum reclaiming, not merely oversold.
  3. Volume z-score over 20 bars is above 0 (above-average participation).
  4. Close is above EMA(50) (do not buy reclaims inside a downtrend).
  5. Cooldown: 60 bars after a losing close before the next entry.
- **Exit:** stop below the round level minus 0.5×ATR(14); target 2R;
  stop trails to breakeven after +1R; 240-bar (4h) time stop.
- **Sizing / risk:** `riskPercent` 1% of balance per trade measured to the
  stop, capped at 25% of balance notional (`maxPercentOfBalance`), so a
  near stop cannot silently become a whole-account position.

Parameters (`roundStep`, `maxDistPct`, `rsiTrigger`, `riskPct`) are document
parameters and can be swept with `parameterOverrides`. Defaults were chosen
from a small grid (step 500/1000/2000 × distance 0.15/0.35/0.6% × RSI
40/45/50) on the synthetic sample below; neighbouring cells were mostly
negative, so treat the defaults as a starting point, not a proven edge.

## Reproduce

Engine commit: `a0e400c` (Hackathon). Data is the engine's synthetic sample
catalog (seeded random walk, not market data — results say nothing about
live performance):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sslq0419-design-round-number-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sslq0419-design-round-number-reclaim/backtest.json \
  --output ./reports
```

`backtest.json`: SIM cash venue, 100,000 USDT starting balance, 20,000
1-minute bars (2025-01-01 to 2025-01-14 in sample time), engine default
fees/fills. The run writes `reports/round-number-reclaim/result.json`;
`result.json` in this directory is that file.

## Result (synthetic sample, USDT)

| Figure | Value |
| --- | --- |
| Final account value | 101,186.63 USDT (from 100,000) |
| Realized PnL | +1,186.63 USDT (+1.19%) |
| Positions | 11 closed, 0 open (9 winners / 2 losers, 81.8%) |
| Orders | 34 |
| Fees paid | 555.10 USDT |
| Max drawdown | 329.07 USDT (0.33%) |
| Profit factor | 4.98 |

Reviewers can check `currencies[0].endingBalance`,
`currencies[0].maxDrawdown` and `trades.closedPositions` in `result.json`.
Small sample (11 trades) on synthetic data: this demonstrates the document
runs end-to-end and the risk rules bind, not that the idea is profitable
live. Next step before any live use would be archived real BTCUSDT bars
over several months and an out-of-sample parameter check.

AI assistance was used to draft this strategy document and README; the
backtest above was run locally with the commands shown and the figures are
the engine's own output.
