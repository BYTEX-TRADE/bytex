# Parabolic SAR flip with ADX trend-strength gate

A SAR flip alone whipsaws on 1-minute bars, so entry also requires ADX(14) above 25 with +DI above -DI: the flip must happen inside an already-strong uptrend. The stop is anchored at the SAR level with a 1.5x ATR buffer (wider than the first version's 0.5x, which noise kept tagging) and the target is 3R with an ATR trail, so confirmed trends can pay for the flips that fail. Parameters were chosen for consistency across several synthetic seeds, not for this seed alone.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Parabolic SAR (0.02/0.2) flips bullish on a bar close AND ADX(14) > 25 AND +DI > -DI.
- Exit: Stop at the SAR level minus 1.5x ATR(14); target 3R; trailing stop 2.5x ATR behind the close after +1R; time stop 360 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Parameters: `adxThreshold` (default 25) is a document parameter.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-psar-adx-flip/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-psar-adx-flip/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-psar-adx-flip/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 20 positions (20 closed, 0 open at the end), win rate 80.0%, USDT PnL +3,156.25 USDT (+0.32%), final USDT equity 1,003,156.25, max drawdown 1,568.31 USDT (0.16%), fees 4,011.84 USDT, profit factor 2.41.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
