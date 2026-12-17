# Parabolic SAR Aroon Trend (`dextermos-dev`)

A trend-following strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Trend Flip:** `ParabolicSar(0.02, 0.2).Direction > 0` (`ind.psar`).
- **Directional Dominance:** `Aroon(25).AroonUp > AroonDown` (`ind.aroon`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-psar-aroon-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-psar-aroon-trend/backtest.json --output ./reports
```

- **Document Validation:** `Parabolic SAR Aroon Trend: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.165s`):** `495` orders, `165` closed positions (`0` open), `33.3%` win rate (`55` winners, `110` losers).
