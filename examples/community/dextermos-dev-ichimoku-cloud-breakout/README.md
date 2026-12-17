# Ichimoku Cloud Breakout (`dextermos-dev`)

A trend-breakout strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Cloud Breakout:** `close > Ichimoku(9, 26, 52).CloudTop` (`ind.ichimoku`).
- **Tenkan/Kijun Alignment:** `ConversionLine > BaseLine`.
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-ichimoku-cloud-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-ichimoku-cloud-breakout/backtest.json --output ./reports
```

- **Document Validation:** `Ichimoku Cloud Breakout: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.175s`):** `504` orders, `168` closed positions (`0` open), `34.5%` win rate (`58` winners, `110` losers).
