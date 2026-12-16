# Donchian MACD Momentum Breakout (`dextermos-dev`)

A volatility-breakout strategy for Bytex built as a declarative `schemaVersion 2.0` document.

## Logic
- **Breakout Trigger:** `close > Donchian(20).Upper` with `excludeCurrent: true` (`ind.donchian`), ensuring the current bar breaks the prior 20-bar high.
- **Momentum Filter:** `MACD(12, 26, 9).Histogram > 0` (`ind.macd`).
- **Risk Management (`risk.exit`):** `1.5x ATR(14)` stop-loss from entry, `2.5R` profit target (`unit: "r"`), and automatic breakeven trail after `+1R`.

## Validation & Backtest (`.NET 10.0.405`)
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dextermos-dev-donchian-macd-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dextermos-dev-donchian-macd-breakout/backtest.json --output ./reports
```

- **Document Validation:** `Donchian MACD Momentum Breakout: valid (0 warnings)`
- **Backtest (`5,000` 1m bars in `0.180s`):** `348` orders, `116` closed positions (`0` open), `20.7%` win rate (`24` winners, `92` losers).
