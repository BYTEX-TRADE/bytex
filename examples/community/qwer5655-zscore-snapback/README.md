# Z-score snapback, regime gated

A long-only mean-reversion strategy document. It buys a stretch, not a
breakout: the close must sit more than two standard deviations below its
50-bar mean, and three independent gates must agree that the stretch is
worth fading before any order is placed.

This is not a parameter variant of the shipped examples. `ema-cross` follows
a trend, `breakout-retest` buys strength through a range high, and
`support-bounce` buys time spent holding above a range low. This strategy
buys statistical stretch, and only inside a ranging regime.

## Idea

Mean reversion fails in two familiar ways: catching a falling knife in a
real trend, and buying capitulation while money is still leaving. The entry
therefore requires all of the following on the same bar close:

| Gate | Rule | What it is for |
| --- | --- | --- |
| Stretch | `zscore(close, 50) < -2` | The move is statistically extended, not merely down. |
| Unwind | `slope(zscore, 3) > 0` | The stretch has stopped deepening; the strategy does not buy the first bar of a collapse. |
| Regime | `ADX(14) < 25` | The market is ranging. In a strong trend a -2 z-score is information, not an opportunity. |
| Flow | `MFI(14) >= 20` | Money flow has not collapsed to capitulation levels. |

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` as shipped; retargeting is one edit
  in `instruments`, but the parameters below were chosen for a liquid
  BTC/USDT-style market.
- Bars: 1-minute, last price. One-minute bars are what the repository's
  sample catalog contains, which keeps the backtest below reproducible
  without a data subscription. On a slower market, lengthen the z-score
  period rather than weakening the gates.

## Position sizing and risk rules

- One position at a time (`onlyWhenFlat`), long only, market entry.
- Size is `riskPercent`: 0.25% of the balance is at risk to a stop
  2.5 × ATR(14) below entry, with the estimated order value capped at 50%
  of the free balance. The cap matters: with a stop this close, an uncapped
  risk-percent size would stake most of the account.
- Exit (`risk.exit`): stop at entry − 2.5 ATR, target at +1.8R, stop moved
  to breakeven once the trade has been +1R, and a 48-bar time stop — a
  snapback that has not happened in 48 minutes is not the trade that was
  entered.
- After a losing close, entries pause for 24 bars (`risk.cooldown`).
- Parameters (`zPeriod`, `zEntry`, `adxCap`, `mfiFloor`, `atrMult`,
  `riskPct`) are document parameters and can be swept without editing nodes.

## Reproduce the run

From the repository root, with this directory copied to
`examples/community/<github-handle>-zscore-snapback/` and the
`documentPath` in `backtest.json` updated to that path:

```sh
# 1. Validate the document (structure and rules; no catalog needed)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/<github-handle>-zscore-snapback/strategy.json

# 2. Write the seeded sample catalog (5,000 synthetic 1-minute BTCUSDT bars,
#    TestData.RandomWalkBars, seed 7) into ./catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Run the backtest configuration shipped beside this README
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/<github-handle>-zscore-snapback/backtest.json \
  --output ./reports
```

`backtest.json` starts the SIM cash venue with 100,000 USDT, uses
`ohlcPath` bar execution, and applies no parameter overrides, so the figures
in `reports/zscore-snapback-regime-gated/result.json` are the figures of the
document as shipped. That file is included beside this README as
`result.json`.

## Engine run (2026-12-28)

Validated and backtested on the engine (commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405):

- `documents validate`: **valid (0 warnings)**.
- Backtest on the seeded 5,000-bar sample catalog
  (2025-01-01T00:01Z to 2025-01-04T11:20Z): 27 orders, **8 closed
  positions** (1 winner, 7 losers, win rate 12.5%), final account value
  **98,931.12 USDT** from 100,000 USDT start (PnL -1,068.88 USDT,
  -1.07%), fees 795.97 USDT, **maximum drawdown 1,068.88 USDT (1.07%)**.

The loss is mostly fees: 795.97 USDT of the 1,068.88 USDT drawdown is
commissions, which matches the fee-sensitivity limitation below. On
synthetic data the strategy shows no reliable edge, which is expected:
neither a random walk nor a synthetic mean-reverting series is a market.
This run proves the document validates, trades and exits as designed; it
is not evidence of profitability.

## Known limitations

- Synthetic sample data proves reproducibility, not performance. A serious
  evaluation needs real BTCUSDT bars over several regimes, imported with
  `bytex catalog import-csv` and named in `backtest.json`.
- 1-minute taker fees are a large share of a 1.8R target; the strategy is
  sensitive to the venue's fee schedule.
- The ADX gate uses the textbook 25 threshold and will sit out some
  profitable snapbacks that begin while ADX is still falling from a trend.
