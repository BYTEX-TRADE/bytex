# DEMA Keltner MFI Compression Thrust (`ydchen-dema-kc-mfi-thrust`)

A community strategy for the BYTEX Trading Engine Hackathon.

## Trading Idea & Market Regime
- **Market & Instrument**: BTC/USDT spot pair (`bx-market:v2/SIM/BTCUSDT`).
- **Timeframe**: 1-hour candles (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- **Market Regime**: Volatility expansion breakouts in trending markets.

Entry requires three independent confirmations:
1. **Channel Breakout**: Bar close breaks above the upper Keltner Channel (`ind.keltner`, period 20, 1.8× ATR(14)).
2. **Low-Lag Trend Alignment**: Double Exponential Moving Average (`ind.dema`, 21-period) sits above the Keltner midline.
3. **Volume-Weighted Momentum**: Money Flow Index (`ind.mfi`, 14-period) is above 55.
4. **Safety & Circuit Breakers**: 2% daily loss limit (`risk.dailyLoss`) and 8-bar post-loss cooldown (`risk.cooldown`).

## Position Sizing & Risk Rules
- **Sizing**: `riskPercent` (1.0% equity risk per trade, capped at 25% of balance).
- **Initial Stop**: 20-bar lowest low (`level.range:low`) buffered by 2.0× ATR(14).
- **Target & Trail**: 2.5R profit target, ATR trailing stop activating at 1.0R, and 72-bar time stop.

## How to Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ydchen-dema-kc-mfi-thrust/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ydchen-dema-kc-mfi-thrust/backtest.json
```
