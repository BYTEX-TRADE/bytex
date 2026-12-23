# Hull slope ignition with EMA trend gate

Enters when the slope of Hull MA(21) over 3 bars crosses above zero while price is above EMA(50): the fast, low-lag Hull average turning up inside an established uptrend. Stop at the prior 20-bar range low minus 3x ATR(14), 4R target, 2x ATR trailing stop after 1R, 720-bar time stop.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Slope of HMA(21) over 3 bars crosses above 0 on a bar close AND close > EMA(50).
- Exit: Stop at the prior 20-bar range low minus 3x ATR(14); target 4R; trailing stop 2x ATR behind the close after +1R; time stop 720 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-hma-slope-ignition/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-hma-slope-ignition/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-hma-slope-ignition/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 22 positions (21 closed, 1 open at the end), win rate 76.2%, USDT PnL +6,739.89 USDT (+0.67%), final USDT equity 906,172.96, max drawdown 3,035.98 USDT (0.30%), fees 4,323.30 USDT, profit factor 2.57.

Robustness check (same document, catalog regenerated with other generator seeds by patching the seed locally; not part of the submitted run): PnL was positive on all six extra seeds tested (11, 23, 42, 101, 202, 303), averaging +10,258 USDT with a worst case of +5,927 USDT. Parameters were chosen from a plateau of neighbouring values, not a single peak.

Synthetic random-walk data with upward drift — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
