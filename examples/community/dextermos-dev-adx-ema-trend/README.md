# ADX EMA Trend Following (`dextermos-dev`)

A trend-following strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Trend Direction:** `EMA(9)` above `EMA(21)` (`ind.ema`).
- **Trend Strength & Directional Bias:** `ADX(14) > 20` and `+DI > -DI` (`ind.adx`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-adx-ema-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-adx-ema-trend/backtest.json --output ./reports
```

- **Document Validation:** `ADX EMA Trend Following: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.165s`):** `432` orders, `144` positions (`143` closed, `1` open), `30.8%` win rate (`44` winners, `99` losers).
