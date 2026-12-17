# Linear Regression HMA Trend

Enters long on 1m bars when Linear Regression(20) has positive slope (> 0) with strong fit (R^2 >= 0.35) and price trades above HMA(21), protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-linreg-hma-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-linreg-hma-trend/backtest.json
```
