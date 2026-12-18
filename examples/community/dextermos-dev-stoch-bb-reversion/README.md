# Stochastic Bollinger Mean Reversion

Enters long on 1m bars when close dips below Bollinger Bands(20, 2.0) lower band while Stochastic(14, 3) %K is oversold (< 25) and %K > %D turns up, protected by a 1.5x ATR stop, 2.0R target, and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-stoch-bb-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-stoch-bb-reversion/backtest.json
```
