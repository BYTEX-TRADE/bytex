# RSI pullback reclaim inside an EMA50 uptrend

Buy-the-dip inside an uptrend, tuned after the first version barely traded: RSI(14) reclaiming 42 (not the classic 30, which almost never fires while price holds above its trend EMA on 1-minute bars) marks the pullback ending, and the EMA(50) gate keeps entries aligned with the trend. The stop sits well below the prior 20-bar range low (3x ATR buffer) so ordinary 1-minute noise does not shake the trade out before the 4R target or the ATR trail can work; parameters were chosen for consistency across several synthetic seeds, not for this seed alone.

- Market: SIM BTCUSDT, 1-minute bars (retarget the instrument in strategy.json for live venues). Long only, spot.
- Entry: RSI(14) crosses above 42 on a bar close AND close > EMA(50).
- Exit: Stop at the prior 20-bar range low minus 3x ATR(14); target 4R; trailing stop 2.5x ATR behind the close after +1R; time stop 720 bars.
- Sizing: riskPercent 0.5% of balance risked to the stop, capped at 10% of balance; only when flat.
- Parameters: `rsiLevel` (default 42) is a document parameter and is wired to the cross reference.
- Original idea, not a parameter tweak of the shipped examples.
- Author: buahrasa01-hub (Discord: merah_apel)

## Reproduce

From the repository root, at Engine commit 0cc833d:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-rsi-mean-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-rsi-mean-reversion/backtest.json --output ./reports
```

Catalog: synthetic sample data from the command above (SIM BTCUSDT 1m, 5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z; the generator's fixed seed is 7, `TestData.RandomWalkBars`). `backtest.json` sets no fee or fill overrides, so the Engine's default simulated fills and taker commissions apply. The run writes `reports/buahrasa01-hub-rsi-mean-reversion/result.json`; the copy submitted here is that file. Validation reports `valid (0 warnings)`.

## Result

Starting balances 1,000,000 USDT + 10 BTC. 14 positions (14 closed, 0 open at the end), win rate 78.6%, USDT PnL +4,079.82 USDT (+0.41%), final USDT equity 1,004,079.82, max drawdown 2,294.30 USDT (0.23%), fees 2,815.62 USDT, profit factor 2.76.

Synthetic random-walk data — these figures verify that the document runs and reproduces, not live performance. On 1-minute bars, fees are a large share of the result; a longer timeframe is the first thing to try before any live use.
