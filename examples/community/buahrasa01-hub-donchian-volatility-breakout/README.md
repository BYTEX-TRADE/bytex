# Donchian breakout with momentum confirmation

Buys close above prior 20-bar Donchian high only when ROC(10)>0; ATR stop, 3R target.

- Market: SIM BTCUSDT, 1-minute bars (retarget instrument in strategy.json for live venues)
- Sizing: riskPercent 0.5%, max 10% of balance; only when flat
- Exit: ATR(14) stop 1.5x, target in R, breakeven trail after 1R, time stop where set
- Original idea, not a parameter tweak of shipped examples.

## Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-donchian-volatility-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-donchian-volatility-breakout/backtest.json --output ./reports
```
Catalog: synthetic sample data, `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (SIM BTCUSDT 1m, 5000 bars, 2025-01-01 to 2025-01-04). Engine commit 0cc833d.

Result (result.json, starting 1,000,000 USDT + 10 BTC): 22 positions, 59.1% win rate, PnL +7,370.80 USDT (+0.74%), max drawdown 3,026.87 USDT, fees 4,419.37 USDT. Synthetic data — figures verify the run, not live performance.
