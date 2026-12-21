# EMA Cross with RSI Momentum Gate and ATR Breakeven Exit (`pawarvinod1967-ema-rsi-trend-pullback`)

## Trading Idea
A long-only trend-momentum strategy written as a BYTEX v2 JSON strategy document. Instead of taking every raw moving-average crossover, it requires `RSI(14) > 52` on the bar close to confirm positive directional momentum and sizes every position dynamically using a structural stop anchored `1.5 * ATR(14)` below the prior 20-bar range low.

## Market and Timeframe
- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (Spot cash simulation)
- **Candle Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars)
- **Dataset:** Deterministic synthetic catalog generated via `Bytex.Examples` (`5,000` bars)

## Entry, Exit and Risk Rules
- **Entry Condition:** `EMA(12)` crosses above `EMA(34)` at bar close **AND** `RSI(14) > 52` (`cond.all`).
- **Position Sizing:** `1.0%` account equity risk (`riskPercent`) calculated against the stop distance (`20-bar range low - 1.5 * ATR(14)`).
- **Stop Loss and Target:** `risk.exit` places an ATR-offset stop below the 20-bar range low and a `2.2R` reward-to-risk profit target.
- **Trailing Protection:** Automatically trails the stop to breakeven once unrealized profit reaches `+1.0R`.

## Reproduce the Run
From the repository root (tested on BYTEX Engine `1.0.1`, `.NET 10.0.100`):

```sh
# 1. Generate the deterministic 5,000-bar synthetic catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the v2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/pawarvinod1967-ema-rsi-trend-pullback/strategy.json --catalog ./catalog

# 3. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/pawarvinod1967-ema-rsi-trend-pullback/backtest.json --output ./reports
```