# Parabolic SAR flip gated by ADX trend strength

Parabolic SAR flips are notoriously whipsaw-prone in sideways markets, so the flip alone is not the signal: entry requires ADX(14) above 25 (a trending, not ranging, market) and +DI above -DI (the trend direction is up). The protective stop is anchored at the SAR level itself, buffered by 0.5x ATR(14), so risk is defined by the same level that generated the entry.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Parabolic SAR (step 0.02, maximum 0.2) direction flips from bearish to bullish AND ADX(14) > 25 AND +DI > -DI.
- Exit: Stop at the SAR level minus 0.5x ATR(14); target 2.5R; trailing stop 2.5x ATR behind the close after +1R; time stop 360 bars.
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

Starting balances 1,000,000 USDT + 10 BTC. 27 positions (27 closed, 0 open at the end), win rate 37.0%, USDT PnL -863.39 USDT (-0.09%), final USDT equity 999,136.61, max drawdown 2,639.50 USDT (0.26%), fees 5,400.79 USDT, profit factor 0.85.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
