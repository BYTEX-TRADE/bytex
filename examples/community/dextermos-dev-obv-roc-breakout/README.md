# OBV ROC DEMA Breakout

Enters long on 1m bars when Rate of Change(10) > 0.1%, OBV slope(5) > 0 confirms volume accumulation, and close > DEMA(21), protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-obv-roc-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-obv-roc-breakout/backtest.json
```
