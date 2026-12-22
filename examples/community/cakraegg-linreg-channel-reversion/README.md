# Linreg channel reversion

Mean reversion against a linear-regression channel, gated by the channel's own slope.

## Idea

A close below the lower band of a regression channel is a stretch, but stretches in a falling channel are
usually just the trend arriving. So the entry needs both:

- **Stretch:** close below the lower band (`level.channel`, lookback 60 bars, k = 2 standard deviations).
- **Regime:** channel slope >= 0 — the channel itself is not falling, so the stretch is against a flat or
  rising mean rather than with a falling one.

Exit is the channel midline (`risk.exit` target at `channel:mid`); the stop sits 0.5 ATR under the lower
band. A 30-bar cooldown after a losing close (`risk.cooldown`) keeps the strategy from re-entering the same
falling stretch bar after bar. Long only, fixed size 0.25 BTC, one position at a time (`onlyWhenFlat`).

Market/timeframe in the submitted run: SIM/BTCUSDT, 1-minute bars. The document is instrument-agnostic
apart from the declared market key; retargeting is one edit.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data is the generated sample catalog (seeded random walk shipped with the examples), so the run is a
determinism check, not profitability evidence:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/cakraegg-linreg-channel-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/cakraegg-linreg-channel-reversion/backtest.json --output ./reports
```

`backtest.json` reads `./catalog` relative to the working directory (repository root above) and starting
balances 1,000,000 USDT + 10 BTC, cash account, engine default fees/fills. No parameter overrides, no seed
of its own — the data generator's seed is fixed in the examples project.

## Result (result.json, this exact run)

- Period 2025-01-01T00:01Z → 2025-01-04T11:20Z, 5,000 bars, 0.77 s
- Orders 57, positions 19 (all closed), win rate 0.0%
- USDT: start 1,000,000.00 → end 999,373.76, PnL −626.24 (−0.06%), fees 474.78
- Max drawdown 626.24 USDT (0.06%), Sharpe −11.19, profit factor 0.00

Honest read: on generated 1-minute data with taker fees, the tight 0.5-ATR stop is hit before the midline
is reached, and fees are most of the loss. Widening the buffer to 2 ATR was tried and was worse
(50 positions, −1,268.06 USDT, fees 1,324.51) because the cooldown then admits far more entries — that
interaction is the interesting part, and it is reported rather than tuned away. A reviewer checking the
figures should rerun the commands above and compare orders/ending balance/max drawdown.
