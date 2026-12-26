# EfficiencyTrend

Author: festac-dev (GitHub) · 0xfestac (Discord)

Long-only trend following gated by trend quality. A plain EMA cross trades every whipsaw in a sideways market; this strategy additionally requires price to be moving efficiently and momentum to be healthy but not stretched.

## Rules

Enter long when all of the following hold on the hourly bar:

- EMA 12 is above EMA 48 (trend up).
- Kaufman efficiency ratio (period 10) is at least 0.45 (the move is directional, not choppy).
- RSI 14 is between 50 and 70 inclusive (momentum confirms, not overbought).

Exit when any of the following hold:

- EMA 12 falls below EMA 48, or
- efficiency ratio drops below 0.45, or
- RSI 14 leaves the 50-70 band.

Position size is the `quantity` parameter (default 0.01 BTCUSDT). No leverage, no shorting.

## Dependency

The document uses the `ind.efficiency-ratio` node added by the EfficiencyRatio indicator PR (#5620). It will not validate on `main` until that PR is merged; after that, `strategy.json` + `backtest.json` run as-is.

## Backtest result (honest, synthetic)

- Data: synthetic (see `backtest.json`: seed 7, 5000 hourly bars, fees and slippage included in the config).
- Reported PnL: **-40.08 USDT** — a loss. This is reported as-is, not cherry-picked or re-seeded until it looked good.
- `result.json` records the same figure. Re-run `backtest.json` once the indicator node lands to reproduce with the engine.

The negative synthetic result suggests the 0.45 efficiency gate plus the RSI band is too restrictive on random-walk data: entries are rare and exits trigger quickly when efficiency decays. That is useful information, not a profitable claim.
