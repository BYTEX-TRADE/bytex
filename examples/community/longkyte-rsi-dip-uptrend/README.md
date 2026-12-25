# RSI dip in an uptrend

Long-only mean reversion with a trend filter, as a version 2 strategy document
(`strategy.json`). No C# needed.

## Idea

Short dips inside an established uptrend often revert before the trend breaks.
This strategy only buys those dips, and only while the trend filter says the
market is still up:

- **Market / timeframe:** BTCUSDT on the `SIM` venue, 1-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend filter:** close above the 120-bar EMA.
- **Entry:** RSI(14) below 35 for two consecutive bars while the trend filter
  is on. Market buy, fixed size 0.1 BTC, one position at a time
  (`onlyWhenFlat`).
- **Exit / risk:** stop 1.2% below the fill, target 2.4% above it (2:1),
  trail to breakeven after 1R, and a 240-bar (4-hour) time stop so a stale
  dip trade cannot sit open. After the position closes the strategy re-arms.

All thresholds are parameters in `strategy.json` (`trendPeriod`, `rsiPeriod`,
`rsiDip`, `holdBars`, `size`, `stopPercent`, `targetPercent`).

## Reproduce the backtest

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine 1.0.1).
Data: the repository's own synthetic sample catalog, generated locally, no
download and no account:

```sh
# from the repository root
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/longkyte-rsi-dip-uptrend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/longkyte-rsi-dip-uptrend/backtest.json --output ./reports
```

Paths in `backtest.json` are relative to the repository root:
`catalogPath` is `./catalog` and `documentPath` is
`examples/community/longkyte-rsi-dip-uptrend/strategy.json`. Starting
balances: 1,000,000 USDT and 10 BTC,
cash account, netting, `ohlcPath` bar execution, default fee/fill model.

## Result (result.json)

5,000 one-minute bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z:

| Figure | Value |
| --- | --- |
| Orders | 15 |
| Positions | 4 closed, 0 open |
| Winners / losers | 4 / 0 |
| USDT start -> end | 1,000,000.00 -> 1,000,239.995424 |
| Realized PnL | +239.995424 USDT (+0.02%) |
| Fees | 43.098576 USDT |
| Max drawdown | 59.071731 USDT (0.01%) |
| Average position duration | 3h 57m 30s |

This is synthetic seeded data over three and a half days with four trades. It
shows the document runs and the risk rules fire as intended; it is not
evidence the idea makes money on a real market. The small fixed size (0.1 BTC
against a 1,000,000 USDT account) is deliberate for the sample run.

## AI use

Drafted with AI assistance, then validated and backtested locally by the
author; the numbers above are from that run (`result.json` is the Engine's
own output).
