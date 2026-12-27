# RSI Trend-Gated Mean Reversion (Paper)

Author: packong

Conservative paper-only community strategy for BTC/USDT 1h on Binance.

## Logic
- Entry (all): close > EMA200 (long-term uptrend), RSI14 < 30 (oversold pullback), MACD histogram > -0.5 (downward momentum not deeply negative).
- Exit (any): RSI14 crosses above 55 (mean reversion complete) or close crosses below EMA200 (trend break).
- Risk: single position, 5% equity sizing, 2% stop loss, 3.5% take profit.

## Why this design
Instead of a common fast/slow EMA crossover, this combines a slow trend gate, an oversold trigger, and a momentum floor, aiming to buy pullbacks only inside an intact uptrend while limiting position size and downside.

## Validation and limitations
Paper execution only. No backtest performance is claimed; thresholds are structural examples that must be validated on venue data before any live use. Fixed MACD histogram thresholds are scale-sensitive across instruments, and ranging markets can produce false oversold signals. Run the repository strategy validation/backtest tooling on this folder before relying on results.
