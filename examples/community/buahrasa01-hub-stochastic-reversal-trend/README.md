# Stochastic oversold reversal inside an EMA200 uptrend

Buy-the-dip inside a primary uptrend: a Stochastic %K/%D bullish cross that happens while %K is still in the oversold zone (< 30) marks short-term selling exhaustion, and the EMA(200) gate keeps those reversals aligned with the larger trend instead of catching falling knives in a downtrend. A 60-bar cooldown after a losing close prevents repeated entries into the same failed dip. The target is a modest 1.5R because this is a mean-reversion entry, not a trend entry.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: Stochastic %K(14,3) crosses above %D on a bar close AND %K < 30 AND close > EMA(200) AND not in post-loss cooldown.
- Exit: Stop at the prior 14-bar range low minus 1.5x ATR(14); target 1.5R; stop moved to breakeven after +0.75R; time stop 240 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Parameters: `oversoldLevel` (default 30) is a document parameter.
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

Starting balances 1,000,000 USDT + 10 BTC. 33 positions (33 closed, 0 open at the end), win rate 36.4%, USDT PnL -3,194.65 USDT (-0.32%), final USDT equity 996,805.35, max drawdown 3,647.52 USDT (0.36%), fees 6,594.65 USDT, profit factor 0.54.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
