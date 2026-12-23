# ADX-filtered Bollinger mean reversion (mcbbssss)

Original community strategy for BYTEX. Validated and backtested 2026-12-23: documents validate = valid (0 warnings); backtest on 5000 one-minute SIM BTCUSDT sample bars: 21 orders, 7 closed positions, win rate 42.9%, PnL -163.14 USDT (-0.02%) on 1,000,000, max drawdown 163.14. result.json included.

## Idea
Mean reversion only works in ranging markets. ADX(14) < 20 filters out trending regimes; then a close below the lower Bollinger band (20, 2 sigma) with RSI(14) < 30 opens a long, exiting at the middle band. Spot long-only.

## Market / timeframe
BTC/USDT spot, 1-minute sample catalog (retarget via instrument ref).

## Entry / exit
- Entry: ADX < 20 AND close < lower band AND RSI < 30, market buy.
- Exit: middle band target, or 1.5 ATR stop below lower band.

## Sizing / risk
Fixed 0.25 BTC size parameter, only when flat, no leverage, spot cash.

## Reproduce
```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/mcbbssss-adx-bollinger-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/mcbbssss-adx-bollinger-reversion/backtest.json --output ./reports
```

## AI disclosure
AI-assisted (Muse + DeepSeek suggestion); built, validated and backtested before submission per hackathon rules.
