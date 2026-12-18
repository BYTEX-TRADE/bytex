# Keltner ADX Trend Breakout

Enters long on 1m bars when close breaks above Keltner Channel(20, 2.0, 10) upper band while ADX(14) > 20 confirms trend strength (+DI > -DI), protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-adx-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-adx-breakout/backtest.json
```
