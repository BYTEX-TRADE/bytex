# HMA Parabolic SAR Donchian Regime Runner (`ydchen-hma-psar-dc-runner`)

A community strategy for the BYTEX Trading Engine Hackathon.

## Trading Idea & Market Regime
- **Market & Instrument**: BTC/USDT spot pair (`bx-market:v2/SIM/BTCUSDT`).
- **Timeframe**: 1-hour candles (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- **Market Regime**: Sustained directional breakouts.

Entry requires three regime-aligned confirmations:
1. **Donchian Breakout**: Bar close breaks above the completed 20-bar Donchian upper band (`ind.donchian`, `excludeCurrent: true`).
2. **Hull Trend Filter**: Bar close trades above Hull Moving Average (`ind.hma`, 21-period).
3. **Parabolic SAR Regime**: Parabolic SAR (`ind.psar`, step 0.02, max 0.20) confirms bullish direction (`direction > 0`).
4. **Safety & Circuit Breakers**: 2% daily loss limit (`risk.dailyLoss`) and 8-bar post-loss cooldown (`risk.cooldown`).

## Position Sizing & Risk Rules
- **Sizing**: `riskPercent` (1.0% equity risk per trade, capped at 25% of balance).
- **Initial Stop**: Anchored to the 20-bar Donchian lower band (`dc:lower`) buffered by 2.0× ATR(14).
- **Target & Trail**: 3.0R profit target, ATR trailing stop activating at 1.0R, and 96-bar time stop.

## How to Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ydchen-hma-psar-dc-runner/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ydchen-hma-psar-dc-runner/backtest.json
```
