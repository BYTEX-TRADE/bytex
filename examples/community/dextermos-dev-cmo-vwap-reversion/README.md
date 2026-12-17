# CMO VWAP Mean Reversion

Enters long on 1m bars when Chande Momentum Oscillator(14) drops below -35 while price is discounted below daily VWAP, targeting a 2.0R snapback with a 1.5x ATR stop and +1R breakeven trail.

## Reproducible Backtest
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-cmo-vwap-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-cmo-vwap-reversion/backtest.json
```
