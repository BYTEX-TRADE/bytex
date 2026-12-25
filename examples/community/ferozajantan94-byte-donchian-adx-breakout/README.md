# Donchian ADX breakout

Trend-following breakout that refuses to trade chop. It buys only when all
three agree on the same bar close:

1. Close breaks above the 20-bar Donchian upper band (current bar excluded,
   so a breakout is actually possible).
2. ADX(14) is at least 18 — a trend exists.
3. +DI is above -DI — the trend points up.

## Market and timeframe

SIM BTCUSDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`),
evaluated on bar close.

## Risk rules

- Size: risk 0.5% of balance per trade, capped at 25% of free quote balance.
- Stop: Donchian middle band minus 2 x ATR(14).
- Target: 2.5R. Trail to breakeven after 1R.
- One position at a time (`onlyWhenFlat`), repeat enabled.

## Reproduce

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Data: the engine's own synthetic sample catalog, 5,000 bars, generated with
the shipped example (deterministic seed in `TestData.RandomWalkBars`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ferozajantan94-byte-donchian-adx-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ferozajantan94-byte-donchian-adx-breakout/backtest.json \
  --output ./reports
```

Validator output: `Donchian ADX breakout: valid (0 warnings)`.

## Reported result (synthetic data — not a profit claim)

From `result.json`, period 2025-01-01T00:01Z to 2025-01-04T11:20Z,
starting balances 1,000,000 USDT + 10 BTC:

- Orders 54, positions 18 (17 closed, 1 open)
- Win rate 58.8% (10 winners, 7 losers)
- USDT PnL +19,786.18 (+1.98%), fees 8,865.74 USDT
- Max drawdown 5,360.21 USDT (0.53%), profit factor 3.11

The sample data is a synthetic random walk, so these figures only prove the
document runs end to end and the risk rules bind. AI tools were used to write
this strategy; it was validated and backtested by the author before submission.
