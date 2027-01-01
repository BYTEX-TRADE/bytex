# Squeeze release (han4284)

Community-strategy submission for the Bytex hackathon. AI assistance was used
to build and verify this submission; every figure below comes from running the
engine in this repository.

## Idea

Volatility compression tends to resolve with a directional expansion, but most
band breakouts are noise. This strategy only arms after the Bollinger band
width has been unusually narrow **relative to its own recent history** — the
z-score of band width over 100 bars below −0.8 for 5 consecutive bars — and
only buys when the release is confirmed two ways at once: the close crosses
above the Keltner (EMA + ATR) upper band, and ADX(14) is above 18 so a trend
is actually forming. Long only, one position at a time.

This is not a parameter change of the shipped examples: the trigger family is
band-width compression (z-scored) plus a Keltner release cross plus an ADX
gate, where the examples use EMA crosses, a Donchian range breakout with an
RSI cap, and support holding.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- Data: the engine's synthetic sample catalog, 20,000 bars,
  2025-01-01T00:01Z → 2025-01-14T21:20Z. Synthetic data — the point is a
  reproducible document and result, not a profit claim.

## Rules

- **Arm:** z-score(Bollinger width, 100) < −0.8 held for 5 bars
  (Bollinger 20 × 2).
- **Entry:** close crosses above Keltner upper (20, k=1.5, ATR 14) on bar
  close while ADX(14) > 18. Market buy, `onlyWhenFlat`.
- **Sizing:** risk 1% of balance per trade (`riskPercent`), stop reference is
  the Bollinger middle.
- **Exit:** stop anchored at the Bollinger middle minus 0.5×ATR(14), target
  2.5R, trail to breakeven after 1R, 90-bar time stop.

## Result (honest headline)

The strategy roughly broke even after fees on synthetic 1-minute data:
−94.68 USDT (−0.09%) on 100,000 USDT starting balance, with 1,188.57 USDT of
fees — the gross edge did not clear trading costs at this timeframe. A looser
variant (z < −0.5, 3 bars, ADX > 15) traded 25 times and did worse
(−882.31 USDT), so the stricter squeeze gate is kept. Figures a reviewer can
check in `result.json`: 18 orders, 6 positions (6 closed, 0 open), win rate
33.3% (2 winners / 4 losers), final balance 99,905.32 USDT, max drawdown
1,481.88 USDT (1.48%), profit factor 0.92. Rerunning the config reproduced
these figures exactly.

## Reproduce

Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405,
Ubuntu. From the repository root:

```sh
dotnet build src/Bytex.Cli
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli --no-build -- documents validate \
  --document examples/community/han4284-squeeze-release/strategy.json
# Squeeze release: valid (0 warnings)
dotnet run --project src/Bytex.Cli --no-build -- backtest \
  --config examples/community/han4284-squeeze-release/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 100,000 USDT with no parameter
overrides; fees and fills are the SIM venue defaults. The engine writes
`reports/han4284-squeeze-release/result.json`; the submitted `result.json` is
that file from the run above.

GitHub: @han4284
