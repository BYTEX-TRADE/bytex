# MACD histogram turn with ADX filter

Buys when MACD histogram crosses above zero while ADX(14) > 20; ATR stop 2R.

- Market: SIM BTCUSDT, 1-minute bars (retarget instrument in strategy.json for live venues)
- Sizing: riskPercent 0.5%, max 10% of balance; only when flat
- Exit: ATR(14) stop 1.5x, target in R, breakeven trail after 1R, time stop where set
- Original idea, not a parameter tweak of shipped examples.

## Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-macd-trend-filter/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-macd-trend-filter/backtest.json --output ./reports
```
Catalog: synthetic sample data, `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (SIM BTCUSDT 1m, 5000 bars, 2025-01-01 to 2025-01-04). Engine commit 0cc833d.

Result (result.json, starting 1,000,000 USDT + 10 BTC): 32 positions (31 closed), 51.6% win rate, PnL +2,672.45 USDT (+0.27%), max drawdown 4,139.94 USDT, fees 6,304.26 USDT. Synthetic data — figures verify the run, not live performance.
