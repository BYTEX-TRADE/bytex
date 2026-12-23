# Stochastic pullback reversal inside an EMA50 uptrend

Buy-the-dip inside an uptrend: a slower Stochastic %K(21,3)/%D bullish cross while %K is still below 40 marks short-term selling exhaustion without demanding a deep oversold print that rarely aligns with the trend gate, and EMA(50) keeps reversals aligned with the larger trend. A 60-bar cooldown after a losing close prevents repeated entries into the same failed dip. The stop is buffered 2.5x ATR below the prior range low so 1-minute noise does not shake trades out early; parameters were chosen for consistency across several synthetic seeds, not for this seed alone.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Stochastic %K(21,3) crosses above %D on a bar close AND %K < 40 AND close > EMA(50) AND not in post-loss cooldown.
- Exit: Stop at the prior 14-bar range low minus 2.5x ATR(14); target 3R; trailing stop 2.5x ATR behind the close after +0.75R; time stop 720 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Parameters: `oversoldLevel` (default 40) is a document parameter.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-stochastic-reversal-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-stochastic-reversal-trend/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-stochastic-reversal-trend/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 18 positions (18 closed, 0 open at the end), win rate 66.7%, USDT PnL +2,870.54 USDT (+0.29%), final USDT equity 1,002,870.54, max drawdown 2,372.22 USDT (0.24%), fees 3,609.93 USDT, profit factor 1.81.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
