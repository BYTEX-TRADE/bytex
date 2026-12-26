# Round-number pin-bar rejection

Long-only reversal strategy (Engine document v2, `strategy.json`) built from
`cond.pattern.pinBar` + `level.round` + `risk.exit` + `risk.cooldown`.
Prepared with AI assistance; all figures below are the Engine's own output
from the run described here (`result.json`).

## Idea

Round numbers (every 1,000 USDT by default) act as psychological support.
When a 1-minute bar probes toward the nearest round level below price and
closes back near it with a long lower wick and a small body — a bullish pin
bar — the level has been tested and rejected, so the strategy buys the
rejection rather than chasing a breakout.

## Rules

- **Market / input:** SIM BTCUSDT, 1-minute `last` bars, evaluated at bar close.
- **Entry (all must hold, only when flat):**
  - bullish pin bar: lower wick ≥ 60% of the bar range, body ≤ 30%;
  - the close is within 250 USDT of the nearest round level below
    (`level.round` step 1,000, `cond.compare` eq with tolerance);
  - cooldown clear: no entry for 30 bars after a losing close.
- **Sizing:** risk 1% of balance per trade (`riskPercent`), capped at 10%
  of balance notional.
- **Exit (`risk.exit`):** stop anchored at the round level, offset 2×ATR(14)
  below it; target 2R; stop trails to breakeven after +1R; no time stop.
- Parameters (`roundStep`, `levelTolerance`, `wickRatio`, `atrMult`,
  `riskPct`, `cooldownBars`) are document parameters and can be swept.

## Backtest

Data is the repository's synthetic sample catalog (seeded random walk,
redistributable, no subscription): 20,000 one-minute bars,
2025-01-01T00:01Z → 2025-01-14T21:20Z. Starting balances 1,000,000 USDT +
10 BTC, simulated venue fees/fills as configured in `backtest.json`.
Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lw2021-round-number-pinbar/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lw2021-round-number-pinbar/backtest.json --output ./reports
```

The validator reports the document valid with 0 warnings. Figures a
reviewer can check in `result.json` (USDT):

| Figure | Value |
| --- | --- |
| Orders / positions | 282 / 94 (93 closed, 1 open) |
| Win rate | 49.5% (46 winners, 47 losers) |
| Total PnL | +13,851.31 USDT (+1.39%) |
| Realized / unrealized | +13,432.72 / +418.59 USDT |
| Fees paid | 18,872.26 USDT |
| Max drawdown | 2,847.26 USDT (0.28%) |
| Profit factor / expectancy | 1.71 / +145.53 USDT |

Note: this is synthetic random-walk data, so the result evidences that the
document runs end-to-end and its risk rules behave as described — it is not
evidence of an edge on a live market. Fees are the dominant cost at
1-minute frequency; widening the ATR stop offset from 0.5 to 2.0 was what
moved the run from fee-dominated churn to the figures above.
