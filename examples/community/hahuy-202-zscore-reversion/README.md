# Z-score reversion with ADX regime filter

A mean-reversion entry that refuses to catch a falling knife in a trend.

## Idea

Most dip-buying rules fail the same way: the dip is the start of a downtrend.
This strategy only buys a statistically stretched dip when the market is
ranging, so the stretch is more likely noise inside a range than new
information.

- **Market / input:** BTCUSDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT` in the
  submitted backtest; retarget the instrument ref to trade another symbol).
- **Entry:** the 200-bar z-score of the close is below **-2** *and* ADX(14) is
  below **20** (ranging regime). Market buy, only when flat.
- **Sizing:** risk-percent sizing at **0.1%** of balance per trade, measured
  against the stop below the lower Bollinger band (200, k=2).
- **Exit:** protective stop 2 ATR below that lower band, target **1.5R**,
  trail to breakeven after **0.75R**, and a **240-bar time stop** so a range
  that never reverts cannot hold capital hostage.
- **Phases:** entry conditions are only active while flat; after a fill the
  document moves to the manage phase until the protective exit closes.

All thresholds are document parameters (`zPeriod`, `zEntry`, `adxCap`,
`atrMult`, `riskPct`), so a sweep can vary them without editing the graph.

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`. Data is the
engine's synthetic sample catalog (seeded random walk, no redistribution
concerns), generated exactly as the CLI guide describes:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/hahuy-202-zscore-reversion/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/hahuy-202-zscore-reversion/backtest.json \
  --output ./reports
```

`backtest.json` starts with 100,000 USDT and 0 BTC on the SIM cash venue,
uses the 20,000 one-minute bars in the sample catalog
(2025-01-01T00:01Z to 2025-01-14T21:20Z), default document parameters, and
the engine's default simulated fees/fills. The run writes
`reports/hahuy-202-zscore-reversion/result.json`; the submitted
`result.json` is that file.

## Result (honest)

| Figure | Value |
| --- | --- |
| Positions | 17 closed, 0 open |
| Win rate | 58.8% (10 winners, 7 losers) |
| Ending balance | 98,702.23 USDT |
| PnL | -1,297.77 USDT (-1.30%) |
| Fees | 3,347.47 USDT |
| Max drawdown | 2,448.64 USDT (2.44%) |
| Profit factor | 0.56 |

The strategy loses on this synthetic series, and the reason is visible:
gross trading is roughly +2,050 USDT before costs, but 3,347 USDT of taker
fees turns it negative. On 1-minute bars with risk-percent sizing the
notional per trade is large relative to the edge, so fees dominate. That is
the finding worth keeping: the regime filter keeps the win rate and drawdown
contained, but this entry needs a slower timeframe, maker fills, or smaller
notional before it can survive its own costs. I would rather submit the
reproducible negative result than tune parameters until a random walk looks
profitable.

AI assistance was used to draft the document and this README; every figure
above comes from running the engine locally and rerunning reproduces them.
