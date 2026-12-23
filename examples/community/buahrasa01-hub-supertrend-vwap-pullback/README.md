# Supertrend regime with VWAP reclaim

Supertrend (10, 3) decides the regime only; it never triggers an entry by itself. The wider multiplier (3 instead of 2) keeps the regime from flipping on ordinary 1-minute noise. Inside an up-regime, a pullback that reclaims daily VWAP on a bar close is the entry, so the strategy buys strength returning to the session's volume-weighted fair value rather than chasing the flip bar. The stop is buffered 2x ATR below the prior range low and the target is 3R, so a reclaim that runs can pay for the ones that fail. Parameters were chosen for consistency across several synthetic seeds, not for this seed alone.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Close crosses above daily VWAP on a bar close AND Supertrend (10, 3) direction is up.
- Exit: Stop at the prior 20-bar range low minus 2x ATR(14); target 3R; stop moved to breakeven after +1R; time stop 180 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-supertrend-vwap-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-supertrend-vwap-pullback/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-supertrend-vwap-pullback/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 8 positions (8 closed, 0 open at the end), win rate 37.5%, USDT PnL -1,900.58 USDT (-0.19%), final USDT equity 998,099.42, max drawdown 3,167.96 USDT (0.32%), fees 1,597.13 USDT, profit factor 0.24.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
