# Trend-quality reclaim

Long-only pullback continuation for BTCUSDT on 1-minute bars, as an Engine
version 2 strategy document (`strategy.json`). It is deliberately slow for a
1-minute chart: most 1-minute strategies pay the venue's 0.1% taker fee so
often that fees, not signals, decide the result. This one trades rarely,
with a wide stop, so a round trip costs a small fraction of one R.

## The idea

A pullback is only worth buying inside a trend that is actually there. Two
numbers from a 240-bar linear regression say whether it is: the slope must be
positive, and R-squared must be at least 0.45, so the line explains a real
share of the movement rather than fitting noise. Inside such a trend, the
entry is the reclaim: price has dipped under the 120-bar EMA and closes back
above it. RSI(14) below 70 keeps the entry from chasing a stretched move,
and ATR(30) must sit between 0.04% and 0.4% of price — below that there is
nothing to catch, above that the stop would be guesswork.

## Entry (all must hold on a bar close)

- `ind.linreg` (240): slope > 0 and R-squared >= 0.45
- Close crosses above EMA(120) (`cond.cross`, bar-close confirmed)
- RSI(14) < 70
- 0.0004 < ATR(30) / close < 0.004
- Guardrails: no open position, 120-bar cooldown after a losing close,
  realised loss today under 2% of balance

## Sizing and exit

- Size risks 0.5% of the free balance to the stop (`riskPercent`), with a
  hard ceiling of 20% of balance in notional. The stop price fed to sizing
  is computed in the graph as close − 3 × ATR, the same distance the exit
  node uses, so the risk figure is the real one.
- Stop: entry − 3 × ATR(30). Target: 2.5R. After +1.5R the stop trails to
  breakeven. Time stop: 480 bars.
- One position at a time (`onlyWhenFlat` plus `risk.maxPositions`).

Parameters (`regressionPeriod`, `minRSquared`, `emaPeriod`, `rsiCap`,
`atrPeriod`, `stopAtrMult`, `riskPct`) are document parameters and can be
swept with `parameterOverrides`.

## Reproduce the run

Data is the repository's own seeded sample catalog, so any reviewer gets the
identical bars: SIM BTCUSDT, 1-minute, 20,000 bars from the seeded random
walk (seed 7, start price 50,000, from 2025-01-01 UTC). It is synthetic
data with a built-in upward drift; the figures below check that the document
runs and the risk caps bind, and say nothing about real markets.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/davidfoxya-trend-quality-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/davidfoxya-trend-quality-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` starts the SIM cash account with 100,000 USDT (no BTC: the
strategy is long-only and buys what it needs). The Engine writes
`reports/trend-quality-reclaim/result.json`; the copy submitted beside this
README is that file.

## Result (Engine run above, `result.json` beside this README)

Run on Engine commit `a0e400c` over the seeded sample catalog (20,000
1-minute bars, 2025-01-01 to 2025-01-14 UTC). Rerunning the commands above
reproduces these figures exactly (verified twice; only the run timestamps
in `result.json` differ).

| Figure | Value |
| --- | --- |
| Orders / fills | 138 / 107 |
| Closed positions | 45 (24 winners, 21 losers, win rate 53.3%) |
| Ending balance | 102,131.52 USDT (start 100,000) |
| Realised PnL | +2,131.52 USDT (+2.13%) |
| Commissions paid | 1,827.08 USDT |
| Max drawdown | 421.38 USDT (0.41%) |
| Profit factor | 2.03 |

Read this honestly: the sample data drifts upward by construction, so a
long-only strategy finishing positive is mostly the data talking. The
useful checks are that entries fire at the intended rarity (45 positions
in 20,000 bars), losses stay near the 0.5%-risk design (largest loser
140.63 USDT), drawdown stays small, and commissions — 1,827 USDT even at
this trade frequency — show why the strategy is deliberately slow. These
figures evidence execution and risk behaviour, not market performance.

## Independent logic check

`simulate.py` replays the same rules in plain Python over synthetic bars
from its own generator (five seeds, 20,000 bars each, 0.1% fee per side).
It exists to catch wiring mistakes before the Engine run, not to estimate
performance: the synthetic drift is strongly positive, so its balances are
an artefact of the data. What it does show is that entries fire at the
intended rarity (roughly 40–50 trades per 20,000 bars) and that exits come
from the stop and target rather than the time stop. See
`simulation-results.json`.

AI tools were used to draft this strategy and its documentation; the rules,
parameters and figures were checked by running them.
