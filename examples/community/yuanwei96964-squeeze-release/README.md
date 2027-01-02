# Volatility squeeze release with momentum confirmation

Long-only BTCUSDT strategy document (v2) for the SIM venue, 1-minute bars.
Directory name on submission: `examples/community/yuanwei96964-squeeze-release/`

## Idea

Most breakouts on 1-minute bars are noise. This strategy only arms after
volatility has actually compressed — Bollinger(50, 2) band width sitting
more than one standard deviation below its own 200-bar mean (width
z-score < -1) for at least 10 consecutive bars, latched — and then buys
the release: the first close above the upper band while RSI(14) > 55 and
price is above EMA200. Compression first, momentum confirmation second;
neither alone is enough to enter.

## Entry (all must hold)

- Squeeze latched: width z-score < -1 held for 10 bars at some point in
  the current entry phase.
- Close crosses above the Bollinger(50, 2) upper band.
- RSI(14) > 55. Price above EMA200.
- 240-bar cooldown after any close has elapsed; daily realised loss
  below 1% of balance; flat only (`onlyWhenFlat`).

## Exit and risk

- Initial stop 2.5x ATR(14) from entry; trailing stop 3x ATR after +1R.
- Momentum exit when RSI(14) falls below 50.
- Sizing `riskPercent` 0.25% measured against the Bollinger midline stop
  wired into `act.order`, capped at 5% of equity. The 2.5x ATR protective
  stop can sit farther than the midline, so realised loss on a stop-out
  can exceed 0.25%; the 5% cap bounds the position either way.
- Daily loss limit 1% of free balance (UTC day).

## Data and reproduction

Synthetic catalog from `write-sample-catalog` (seed fixed at 7, start
price 50,000 in `examples/Bytex.Examples/TestData.cs`), repo commit
3019939dab7045b6fc9102ba1a93f1e6407f760e, .NET SDK 10.0.405,
starting balance 100,000 USDT.

```bash
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuanwei96964-squeeze-release/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuanwei96964-squeeze-release/backtest.json --output ./reports
```

Validation: valid, 0 warnings. `result.json` is the 5,000-bar engine
output; `result-20k.json` / `backtest-20k.json` are the 20,000-bar
sanity run (delete `./catalog` and regenerate with 20000 first).

## Results

| Window | Orders | Positions | Win rate | Ending USDT | PnL | Fees | Max DD | PF |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 5,000 bars | 45 | 15 | 13.3% | 99,856.16 | -143.84 | 149.89 | 182.39 | 0.19 |
| 20,000 bars | 189 | 63 | 17.5% | 99,436.96 | -563.04 | 628.09 | 613.35 | 0.26 |

## Honest notes

- Synthetic random-walk data: these numbers show the document runs end
  to end with its risk rules engaged, not a real-market edge. Fees
  exceed the loss itself in both windows — on 1-minute bars the fee
  load is the strategy's main opponent, which is exactly why the
  squeeze gate and the 240-bar cooldown exist.
- First version (BB20/EMA100, 90-bar losing-close cooldown) traded 33
  positions in 5,000 bars for -315.99 USDT; parameters were then
  lengthened in-sample to the values above. Treat both windows as
  in-sample.
- AI disclosure: prepared with AI assistance, then validated and
  backtested for real with the engine before submission; figures are
  the engine's own outputs.
