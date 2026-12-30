# RSI dip in an uptrend

A mean-reversion entry with a trend filter, as a strategy document (no C#).
It buys short-term dips only while the market is still in an uptrend, instead
of buying every oversold reading including the ones in a downtrend, where
oversold tends to stay oversold.

## Rules

- **Market / timeframe:** `bx-market:v2/SIM/BTCUSDT`, one-minute bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (long, market, only when flat):** RSI(7) below 30 **and** the close
  above EMA(50). RSI uses a short period because the document runs on
  one-minute bars; a 14-period RSI almost never prints below 30 while the
  close is still above the trend EMA on this data, so the strategy would
  simply never trade.
- **Exit:** close the position when RSI(7) rises above 70, i.e. the dip has
  fully mean-reverted. There is no stop-loss node; the trend filter is the
  risk control on entry, and position size is fixed.
- **Sizing:** fixed 0.25 BTC per trade, one position at a time
  (`onlyWhenFlat`).

All five numbers (RSI period, oversold level, exit level, trend EMA period,
size) are document parameters, so they can be overridden from the backtest
configuration without editing the graph.

## Data

The reported run uses the engine's own synthetic sample catalog: a seeded
random walk, not real market data. It is generated deterministically
(`TestData.RandomWalkBars`, seed 7, start price 50,000, first bar
2025-01-01T00:01:00Z), so anyone can regenerate the exact input:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
```

That writes the SIM BTCUSDT instrument and 50,000 one-minute bars
(2025-01-01T00:01:00Z to 2025-02-04T17:20:00Z) into `./catalog`.

## Reproduce the run

From the repository root, at engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/hawdiias-rsi-dip-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/hawdiias-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash venue with 1,000,000 USDT and 10 BTC,
uses the engine's default fee and fill models, and names the strategy
document by path. The engine writes `reports/hawdiias-rsi-dip-trend/result.json`;
the copy submitted here as `result.json` is that file, and rerunning the
commands above reproduces its figures exactly (only the run timestamps and
elapsed time differ).

## Result

Figures a reviewer can check in `result.json` (USDT unless stated):

| Figure | Value |
|---|---|
| Iterations (bars) | 50,000 |
| Orders | 220 |
| Positions (closed / open) | 110 (110 / 0), all long |
| Winners / losers | 21 / 89 (win rate 19.1%) |
| Starting balance | 1,000,000 |
| Ending balance | 992,624.27 |
| Total PnL | -7,375.73 (-0.74%) |
| Commissions | 6,791.12 |
| Max drawdown | 7,490.17 (0.75%) |

The strategy loses money on this synthetic series, and most of the loss is
commissions: 6,791.12 of the 7,375.73 USDT lost is fees, because a
one-minute mean-reversion trade pays the default taker fee twice for a move
that is usually smaller than the round-trip cost. That is the honest result
of the run as configured; the submission is the strategy, its trend filter,
and a backtest anyone can reproduce, not a claim that it is profitable on a
random walk. On real data the first things to change would be a longer bar
interval and a fee assumption that matches the venue actually traded.
