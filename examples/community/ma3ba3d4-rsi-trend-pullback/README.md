# RSI Trend Pullback with ATR Risk (`ma3ba3d4-rsi-trend-pullback`)

## Trading Idea
An original trend-continuation pullback strategy for `SIM/BTCUSDT` on **1-minute** bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`):
- **Trend Filter:** `EMA(21)` must be strictly above `EMA(55)` (`cond.compare` `gt`).
- **Pullback Entry:** `RSI(14)` must dip below `40` (`cond.compare` `lt`) while the uptrend holds (`cond.all`), entering long at market only when flat (`onlyWhenFlat: true`).
- **Position Sizing & Risk Rules (`risk.exit`):**
  - Sized at `1%` account risk (`sizing.mode: "riskPercent"`).
  - Stop-loss anchored to the 20-bar range low minus `1.5 * ATR(14)`.
  - Take-profit at `2.5R`.
  - Automatic trailing stop moves to breakeven (`0`) after reaching `1R`.

## Reproduce the Run
From the repository root:

```sh
# 1. Generate deterministic 1,500-bar 1-minute dataset (seed=42)
python examples/community/ma3ba3d4-rsi-trend-pullback/generate_bars.py

# 2. Populate local catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p examples/community/ma3ba3d4-rsi-trend-pullback/catalog -f examples/community/ma3ba3d4-rsi-trend-pullback/sim_btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p examples/community/ma3ba3d4-rsi-trend-pullback/catalog -f examples/community/ma3ba3d4-rsi-trend-pullback/bars_sim_btcusdt.csv -k bars -i bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider

# 3. Validate strategy document
dotnet run --project src/Bytex.Cli -- documents validate --catalog examples/community/ma3ba3d4-rsi-trend-pullback/catalog --document examples/community/ma3ba3d4-rsi-trend-pullback/strategy.json

# 4. Run backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ma3ba3d4-rsi-trend-pullback/backtest.json --output ./reports
```

## Backtest Results (`result.json`, `USDT`)
- **Period:** `2026-01-01T00:00:00Z` -> `2026-01-02T00:59:00Z` (`1500` 1-minute bars)
- **Orders / Positions:** `21` orders, `7` closed positions (`0` open)
- **Starting Balance:** `1,000,000.00 USDT`
- **Ending Balance:** `1,094,138.51855062 USDT` (`+9.41%` return)
- **Realized PnL:** `94,138.51855062 USDT`
- **Total Commissions:** `14,650.82317100 USDT`
- **Max Drawdown:** `14,918.89908020 USDT` (`1.37%`)
