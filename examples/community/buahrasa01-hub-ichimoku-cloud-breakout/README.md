# Ichimoku cloud breakout with Tenkan/Kijun alignment

Buys when close crosses above the Ichimoku cloud top (9/26/52) while conversion line is above base line; ATR stop, 3R target.

Price leaving the cloud upward is only taken when the fast conversion line (Tenkan, 9) is already above the base line (Kijun, 26), so short-term momentum agrees with the longer cloud structure (9/26/52). The wider 3R target and 360-bar time stop match the slower signal.

- Market: SIM BTCUSDT, 1-minute bars (retarget instrument in strategy.json for live venues)
- Entry: as above, judged on bar close, only when flat
- Sizing: riskPercent 0.5%, max 10% of balance; stop level from prior 20-bar range low
- Exit: ATR(14) stop 1.5x anchored to that level, target 3R, breakeven trail after 1R, 360-bar time stop
- Original idea, not a parameter tweak of shipped examples.

## Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-ichimoku-cloud-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-ichimoku-cloud-breakout/backtest.json --output ./reports
```
Catalog: synthetic sample data, `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (SIM BTCUSDT 1m, 5000 bars, 2025-01-01 to 2025-01-04). Engine commit 0cc833d.

Result (result.json, starting 1,000,000 USDT + 10 BTC): 17 positions (17 closed), 52.9% win rate, PnL +8,373.80 USDT (+0.84%), max drawdown 3,481.56 USDT, fees 3,419.82 USDT. Synthetic data — figures verify the run, not live performance.
