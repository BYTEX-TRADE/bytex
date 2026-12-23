# CCI zero-line cross with ATR trailing stop

Momentum-regime flip rather than an overbought chase: enter when CCI(20) crosses up through zero — the point where typical price moves from below its 20-bar mean to above it — but only while price is already above EMA(50), so counter-trend zero crosses in a downtrend are skipped. The exit lets a confirmed move run: a 3R target with a 2x ATR(14) trailing stop once the trade is 1R in profit.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: CCI(20) crosses above 0 on a bar close AND close > EMA(50).
- Exit: Stop at the prior 20-bar range low minus 1.5x ATR(14); target 3R; trailing stop 2x ATR behind the close after +1R; time stop 360 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Parameters: `cciPeriod` (default 20) and `emaPeriod` (default 50) are document parameters.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-cci-zero-cross/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-cci-zero-cross/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-cci-zero-cross/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 38 positions (37 closed, 1 open at the end), win rate 64.9%, USDT PnL +4,870.78 USDT (+0.49%), final USDT equity 1,004,870.78, max drawdown 3,455.87 USDT (0.35%), fees 7,521.65 USDT, profit factor 1.68.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
