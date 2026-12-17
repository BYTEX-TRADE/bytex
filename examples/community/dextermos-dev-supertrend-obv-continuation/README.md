# Supertrend EMA Continuation (`dextermos-dev`)

A trend-continuation strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Regime Filter:** `Supertrend(10, 3.0).Direction > 0` (`ind.supertrend`).
- **Trend Confirmation:** `close > EMA(34)` (`ind.ema`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.2R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-supertrend-obv-continuation/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-supertrend-obv-continuation/backtest.json --output ./reports
```

- **Document Validation:** `Supertrend EMA Continuation: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.324s`):** `537` orders, `179` closed positions (`0` open), `28.5%` win rate (`51` winners, `128` losers).
