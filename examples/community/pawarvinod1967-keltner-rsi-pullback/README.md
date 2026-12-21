# Keltner Channel + RSI Momentum Pullback (`pawarvinod1967-keltner-rsi-pullback`)

## Strategy Idea
Captures sustained upward volatility expansions when price closes above the upper Keltner Channel (`EMA(20) + 2.0 * ATR(14)`) while `RSI(14)` confirms healthy momentum (`52 <= RSI <= 74`) without extreme overbought exhaustion.

## Market & Timeframe
- **Market:** `BTCUSDT` Spot/Perp (sample catalog)
- **Timeframe:** `1h`

## Risk Rules
- **Stop Loss:** Volatility-adjusted `1.8 * ATR(14)` below entry close.
- **Take Profit:** Fixed `2.2R` reward-to-risk target.
- **Position Sizing:** `1.0%` account equity risk per trade.