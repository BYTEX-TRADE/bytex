# WMA Ribbon MFI ROC Pullback (`ydchen-wma-mfi-roc-pullback`)

A community strategy for the BYTEX Trading Engine Hackathon.

## Trading Idea & Market Regime
- **Market & Instrument**: BTC/USDT spot pair (`bx-market:v2/SIM/BTCUSDT`).
- **Timeframe**: 1-hour candles (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- **Market Regime**: Trend-following pullback continuations.

Entry requires four aligned filters:
1. **Weighted Trend Ribbon**: Fast WMA(34) (`ind.wma`) above Slow WMA(89) (`ind.wma`).
2. **Pullback Reclaim**: Bar close holds above WMA(34).
3. **Money Flow Confirmation**: MFI(14) (`ind.mfi`) above 52.
4. **Rate-of-Change Impulse**: ROC(10) (`ind.roc`) positive (`> 0`).
5. **Safety & Circuit Breakers**: 2% daily loss limit (`risk.dailyLoss`) and 8-bar post-loss cooldown (`risk.cooldown`).

## Position Sizing & Risk Rules
- **Sizing**: `riskPercent` (1.0% equity risk per trade, capped at 25% of balance).
- **Initial Stop**: 20-bar lowest low (`level.range:low`) buffered by 2.0× ATR(14).
- **Target & Trail**: 2.5R profit target, ATR trailing stop activating at 1.0R, and 72-bar time stop.

## How to Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ydchen-wma-mfi-roc-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ydchen-wma-mfi-roc-pullback/backtest.json
```
