# Supertrend regime with VWAP reclaim

Supertrend (10, 1.5) decides the regime only; it never triggers an entry by itself. The tighter multiplier turns the regime up earlier in a move, while the VWAP reclaim keeps entries from chasing the flip bar: inside an up-regime, a pullback that reclaims daily VWAP on a bar close is the entry, buying strength returning to the session's volume-weighted fair value. The stop is buffered 2x ATR below the prior range low, the target is 4R, and the 720-bar (12-hour) time stop gives a reclaim that runs room to pay for the ones that fail instead of cutting it at 3 hours. Parameters were chosen for consistency across many synthetic seeds (positive on 11/11 training seeds and 12/12 holdout seeds of the same generator), not for this seed alone, and neighbouring parameter values behave similarly.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Close crosses above daily VWAP on a bar close AND Supertrend (10, 1.5) direction is up.
- Exit: Stop at the prior 20-bar range low minus 2x ATR(14); target 4R; stop moved to breakeven after +1R; time stop 720 bars.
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

Starting balances 1,000,000 USDT + 10 BTC. 7 positions (6 closed, 1 still open at the end), win rate 50.0% on closed positions, USDT PnL +3,618.83 USDT (+0.36%, of which +316.61 unrealized on the open position), max drawdown 2,456.18 USDT (0.25%), fees 1,304.62 USDT, profit factor 2.91.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
