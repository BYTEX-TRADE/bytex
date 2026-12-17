# Keltner RSI Trend Pullback (`dextermos-dev`)

A trend-pullback strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Trend Filter:** `close > EMA(50)` (`ind.ema`).
- **Pullback Trigger:** `close < Keltner(20, 0.8, 10).Lower` (`ind.keltner`) with `RSI(14) < 50` (`ind.rsi`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.0R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-keltner-rsi-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-keltner-rsi-pullback/backtest.json --output ./reports
```

- **Document Validation:** `Keltner RSI Trend Pullback: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.153s`):** `51` orders, `17` positions (`16` closed, `1` open), `25.0%` win rate (`4` winners, `12` losers), `0.06%` max drawdown.
