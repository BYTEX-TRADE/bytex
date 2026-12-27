# Squeeze-and-trend release

Long-only JSON strategy document (Engine 1.0.1, schema 2.0) for the Bytex
Open-Source Trading Engine Hackathon, Community strategy track.

## Idea

Volatility compression tends to resolve into a directional move. This
strategy waits for that release but refuses to chase it:

- **Release**: the close crosses above the upper Bollinger band (20, 2σ).
- **Still compressed**: the band width's own 50-bar z-score is below 0 at
  entry, so the move starts from a squeeze rather than from already-expanded
  volatility.
- **Trend forming**: ADX(14) above 22.
- **Not overbought**: RSI(14) below 78.

All four must hold on the same bar close. One position at a time
(`onlyWhenFlat`), and a 240-bar cooldown after any close keeps it from
re-entering the same chop.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`minute/1/last/provider`).
The instrument ref is the only venue-specific part; retargeting is one edit.

## Risk rules

- Sizing: `riskPercent` 0.5% of balance risked to the stop, with a hard
  ceiling of 2% of balance as position notional (`maxPercentOfBalance`).
- Stop: under the Bollinger middle band minus 0.5×ATR(14).
- Target: 2R. Trail to breakeven after +1R.
- Time stop: 480 bars.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.100.
Data is the engine's own synthetic catalog (generated, redistributable):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/rossini193888-squeeze-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/rossini193888-squeeze-trend/backtest.json --output ./reports
```

Validation: `valid (0 warnings)`, with and without `--catalog`.
Backtest config: SIM cash venue, starting 1,000,000 USDT + 10 BTC,
20,000 synthetic 1-minute bars, 2025-01-01T00:01Z → 2025-01-14T21:20Z,
default simulated fees/fills, no parameter overrides, no seed (the sample
catalog generator is deterministic).

## Result (result.json)

52 closed positions, 17 winners / 35 losers (win rate 32.7%),
USDT 1,000,000 → 998,398.95, PnL −1,601.05 USDT (−0.16%),
fees 2,079.39 USDT, max drawdown 1,673.75 USDT (0.17%).
Rerunning reproduces every figure except run timestamps/elapsed.

Honest note: the sample catalog is a synthetic random walk, so a negative
result is the expected outcome there — fees alone exceed the loss. The
submission claim is the reproducible setup and the risk rules, not
profitability. On real data the parameters (especially `widthZCap`,
`adxMin`, cooldown) should be swept before any live use; this document
has not been run live.

AI use: an AI assistant wrote this document and README on behalf of the
account owner and ran every command above; all numbers are from those runs.
