# Bollinger squeeze breakout

Buys when close crosses above the upper Bollinger Band (20, 2) while band width is below its 100-bar mean (z-score < 0, a relative squeeze); ATR stop, 2.5R target.

Volatility contraction (band width below its own 100-bar mean, z-score < 0) followed by a close through the upper Bollinger Band (20, 2) is treated as the start of an expansion move, not as overbought. Entry needs both on the same bar close.

- Market: SIM BTCUSDT, 1-minute bars (retarget instrument in strategy.json for live venues)
- Entry: as above, judged on bar close, only when flat
- Sizing: riskPercent 0.5%, max 10% of balance; stop level from prior 20-bar range low
- Exit: ATR(14) stop 1.5x anchored to that level, target 2.5R, breakeven trail after 1R, 240-bar time stop
- Original idea, not a parameter tweak of shipped examples.

## Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-bollinger-squeeze-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-bollinger-squeeze-breakout/backtest.json --output ./reports
```
Catalog: synthetic sample data, `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (SIM BTCUSDT 1m, 5000 bars, 2025-01-01 to 2025-01-04). Engine commit 0cc833d.

Result (result.json, starting 1,000,000 USDT + 10 BTC): 28 positions (28 closed), 46.4% win rate, PnL +4,892.54 USDT (+0.49%), max drawdown 4,900.85 USDT, fees 5,613.59 USDT. Synthetic data — figures verify the run, not live performance.
