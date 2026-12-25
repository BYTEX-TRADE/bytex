# Donchian breakout with an ADX regime filter

A breakout strategy that only trades when a trend is actually in progress, and
that leaves every position with a protective stop the moment it opens.

## Idea

Most breakout systems lose their money on the false ones: a price pokes past a
channel in a market that is ranging, and comes straight back. This one asks the
market to prove it is trending before it takes the breakout.

- **Entry.** The close crosses above the Donchian upper band of the last
  `breakout` bars. The band excludes the current bar, so the level the price has
  to clear is the high of the bars before it, not a high the price itself just
  set.
- **Regime filter.** ADX(14) at or above `regime` (18 by default) on the same
  bar. A breakout inside a flat market is skipped even when the price clears the
  channel.
- **Exit.** Two exits, whichever comes first: the close crossing back below the
  Donchian middle band (the trend has stopped making higher highs), or the
  protective stop that `risk.exit` places at 2 ATR below the fill when the
  position opens.
- **Size.** A fixed `size` (0.5 BTC by default) per entry, so the test isolates
  the signal rather than the sizing.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, minute bars, long only (the SIM instrument is spot,
so a sell that is not a close would be a short the venue does not allow).

## Risk rules

- One position at a time: entries are gated by the same channel the exit reads,
  and a second buy while a position is open adds to it, which the fixed size
  keeps small.
- The stop is placed by `risk.exit` at 2 x ATR(14) from the fill, so the stop
  widens when the market is noisier and tightens when it is quiet.
- The Donchian middle-band exit closes a position that has stopped trending,
  which is the failure mode a stop alone does not catch.

## How to run it

```bash
# a synthetic catalog, so the numbers below reproduce without a data subscription
dotnet run -c Release --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/donchian-adx-breakout/strategy.json --catalog ./catalog

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/donchian-adx-breakout/backtest.json
```

## Result on the sample catalog

```
Period:      2025-01-01T00:01:00Z -> 2025-01-14T21:20:00Z
Iterations:  20000 in 1.52s
Orders:      904   Positions: 241 (closed 240, open 1)
Win rate:    22.9 %   Winners: 55   Losers: 185   Avg duration: 00:18:29
[USDT] start 1,000,000.00  end 938,891.23  pnl -13,778.41 (-1.38%)
       fees 16,711.33  max drawdown 13,886.34 (1.39%)
       sharpe -34.78  sortino -14.53  profit factor 0.30  expectancy -57.18
```

**Read this number honestly: it is a loss, and it is not evidence about the
idea.** The catalog this runs on is `write-sample-catalog`'s synthetic random
walk, which has no trend to find, so a trend-following system pays the spread
and the fees and nothing else. What the run does show is that the document
loads, validates with zero warnings, trades, and exits: 240 closed positions,
every one of them closed by the middle-band rule or the ATR stop, with no
position left without a stop. On real bars the same document is the test worth
running, and the two parameters that would move it are `breakout` and `regime`.

## What would make it better

- A trailing stop once the trade is 2R in profit (the `trail` field of
  `risk.exit`), so a trend that keeps going is not cut at the middle band.
- A volatility-scaled size instead of a fixed one, so a 2 ATR stop risks the
  same money in a quiet market and a loud one.
