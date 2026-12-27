# Trend pullback reclaim

Long-only pullback strategy for BTC/USDT 1-minute bars, as a Bytex version 2
strategy document (`strategy.json`). No C# and no plugin nodes: every node type
is built in (`data.bars`, `ind.ema`, `ind.adx`, `ind.rsi`, `ind.atr`,
`cond.cross`, `cond.compare`, `cond.all`, `act.order`, `risk.exit`).

## Idea

Breakout entries pay up for confirmation; EMA-cross entries buy strength after
it has already moved. This strategy instead waits inside an established
uptrend for a dip, and buys the reclaim:

- **Trend filter** — close above the 100-bar EMA **and** ADX(14) at or above
  20, so entries only happen while a trend measurably exists, not in chop.
- **Pullback trigger** — close crosses back above the 20-bar EMA at the bar
  close. The dip below the fast EMA is the pullback; the reclaim is the entry.
- **Not stretched** — RSI(14) below 65 at entry, so the reclaim is not bought
  after momentum has already run.
- **Risk** — position sized to risk 1% of balance to the stop
  (`riskPercent`, capped at 25% of balance notional). The stop sits 0.5 ATR
  below the fast EMA, i.e. below the level whose reclaim justified the trade:
  if price loses that level again, the idea was wrong. Target is 2R, the stop
  trails to breakeven after 1R, and a 240-bar time stop closes a pullback
  that goes nowhere.
- One position at a time (`onlyWhenFlat`), phases keep entry conditions
  inactive while a position is open, and the strategy repeats.

All thresholds are document parameters (`fastEma`, `slowEma`, `adxFloor`,
`rsiCap`, `riskPct`), so a sweep can vary them without editing the graph.

## Reproduce

Verified on BYTEX Engine `1.0.1` at commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`.NET SDK 10.0.405`).

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuliangw12-jpg-trend-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuliangw12-jpg-trend-pullback/backtest.json --output ./reports
```

- **Dataset**: Engine-generated deterministic synthetic sample catalog via `Bytex.Examples` (`TestData.RandomWalkBars`, 20,000 one-minute `SIM` `BTCUSDT` bars covering `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`, `startPrice = 50,000`, `seed = 7`).
- **Account & execution assumptions**: `SIM` cash account with starting balances `1,000,000 USDT` and `10 BTC`, default SIM fee and fill model (`bookDepth`, `partialFills` with `barVolumeShare = 0.1`), and default document parameter values (`fastEma = 20`, `slowEma = 100`, `adxFloor = 20`, `rsiCap = 65`, `riskPct = 1`, no overrides).
- **Document validation**: `Trend pullback reclaim: valid (0 warnings)` both standalone and with `--catalog ./catalog`.

## Results

From `result.json` (produced directly by `reports/yuliangw12-jpg-trend-pullback/result.json` and confirmed bit-for-bit reproducible on rerun):

- **Fills**: `3,076` fills across `702` orders and `234` closed long positions (`39` winners, `195` losers, `16.7%` win rate, `0` open positions; `2,608` partial/bounded fills under the default 10% bar-volume participation limit)
- **Final account value (USDT)**: `904,176.58905112 USDT` (starting `1,000,000.00 USDT`; realized/total PnL `-95,823.41094888 USDT` / `-9.58%`; total commissions `111,241.37726253 USDT`; `BTC` balance unchanged at `10.00 BTC`)
- **Maximum drawdown**: `96,178.32243936 USDT` (`9.61%`)

Additional summary metrics (`USDT`): Sharpe `-52.74`, Sortino `-15.25`, profit factor `0.07`, expectancy `-409.50 USDT`, average position duration `00:13:31.7948717`, faulted strategies `0`.

AI disclosure: this strategy document and README were drafted with AI
assistance and verified by running the commands above.
