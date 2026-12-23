# Supertrend regime with VWAP reclaim

Buys when close crosses back above daily VWAP while Supertrend (10, 2) direction is up; ATR stop, 2R target.

Supertrend (10, 2) decides the regime only; it never triggers an entry by itself. Inside an up-regime, a pullback that reclaims daily VWAP on a bar close is the entry, so the strategy buys strength returning to the session's volume-weighted fair value rather than chasing the flip bar.

- Market: SIM BTCUSDT, 1-minute bars (retarget instrument in strategy.json for live venues)
- Entry: as above, judged on bar close, only when flat
- Sizing: riskPercent 0.5%, max 10% of balance; stop level from prior 20-bar range low
- Exit: ATR(14) stop 1.5x anchored to that level, target 2R, breakeven trail after 1R, 180-bar time stop
- Original idea, not a parameter tweak of shipped examples.

## Reproduce
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-supertrend-vwap-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-supertrend-vwap-pullback/backtest.json --output ./reports
```
Catalog: synthetic sample data, `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (SIM BTCUSDT 1m, 5000 bars, 2025-01-01 to 2025-01-04). Engine commit 0cc833d.

Result (result.json, starting 1,000,000 USDT + 10 BTC): 9 positions (9 closed), 33.3% win rate, PnL -2,415.93 USDT (-0.24%), max drawdown 3,819.42 USDT, fees 1,795.82 USDT. Synthetic data — figures verify the run, not live performance.
