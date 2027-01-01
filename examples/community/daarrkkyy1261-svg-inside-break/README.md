# Inside bar break

One bar of compression, taken in the direction of the trend. An inside bar is a
bar whose whole range sits inside the bar before it: for that bar the market
stopped making new ground in either direction. This strategy buys the close that
takes out the inside bar's high while the price is above its 200-bar EMA, on the
reading that a market that compressed inside an uptrend tends to resolve upward,
and puts the stop under the inside bar's low, where the compression would be
proven wrong.

`strategy.json` is an Engine strategy document (v2). No C#.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, the sample instrument the repository's
  example generator writes.
- Series: 1-minute last-trade bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`.
- 15,000 bars, 2025-01-01 00:01 UTC to 2025-01-11 10:00 UTC.
- The bars are synthetic: `TestData.RandomWalkBars`, written by the repository's
  `write-sample-catalog` example, a fixed walk with no seed argument, so the same
  command gives the same bars anywhere. It is a random walk, not a market: the
  figures below describe how these rules behave on that data, not an edge.

## Rules

All of it on closed bars:

1. **Inside bar** - the previous bar's high is below the high of the bar before
   it, and its low is above that bar's low (`level.prevBar` twice, back 1 and 2).
2. **Break** - the current close is above the inside bar's high.
3. **Trend** - the close is above the 200-bar EMA.
4. **Cooldown** - no entry for 60 bars after any close.

Exit and risk:

- **Stop**: 2.5 ATR(14) below the inside bar's low. The stop is deliberately wide;
  see the note on commissions below.
- **Breakeven**: the stop moves to the entry once the trade is 1R in profit.
- **Target**: 6R. On this data that is a cap, not a plan: no trade reached it and
  the winners left on the time stop.
- **Time stop**: 150 bars.
- **Sizing**: 0.5% of the balance risked between entry and stop, capped at 50% of
  the free quote balance in notional per order.
- One position at a time, long only (spot, cash account).

## Reproduce

From the repository root, on engine commit
`3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405:

```sh
# A FRESH directory: write-sample-catalog appends to a catalog that already
# exists, so reusing one doubles the bars and changes every number below.
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-inside 15000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/daarrkkyy1261-svg-inside-break/strategy.json \
  --catalog ./catalog-inside

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/daarrkkyy1261-svg-inside-break/backtest.json
```

`result.json` here is the engine's own output from step 3, unedited. Two runs give
identical figures to the cent.

## Results

SIM cash account, 1,000,000 USDT and 10 BTC at the start, `bookDepth` and
`partialFills`, 15,000 one-minute bars, 245 orders.

| | |
| --- | --- |
| Positions | 68 opened, 68 closed, 0 open (all long) |
| Win rate | 55.9% (38 winners, 30 losers) |
| Average winner / loser | +3,547.60 / -2,351.65 USDT (1.51 : 1) |
| Largest winner / loser | +9,177.57 / -3,976.11 USDT |
| Average hold | 2h 03m 49s |
| Ending balance | 1,064,259.31998932 USDT |
| Realised PnL | +64,259.31998932 USDT (+6.43%) |
| Commissions | 69,560.32161175 USDT |
| Max drawdown | 12,211.50781931 USDT (1.22%) |
| Profit factor | 1.91 |
| Sharpe / Sortino | 8.42 / 25.49 |
| Expectancy | 944.99 USDT per trade |

Exits: 29 by stop (-69,480 USDT in total), 39 by market order (+133,738), which
here means the 150-bar time stop; the 6R target was never reached.

Gross of commissions the run made 133,819 USDT and paid 69,560 in commissions, so
roughly half of the gross is fees. Read the net with that in mind.

## The parameter that matters is the stop, not the pattern

Commissions on this venue are 0.1% of notional on each side, so a round trip costs
0.2% of the position. The stop distance decides what that is worth in R. The first
version of this strategy put the stop 0.5 ATR under the inside bar with a 3R target
and a 20-bar cooldown: the stop was a fraction of a percent wide, the round trip
cost about as much as the risk, and the run made 151 trades, won 28.5% of them and
lost 8.49% net (commissions 143,723.84). Widening the stop and slowing the entries
turns the same pattern positive:

| Stop | Target | Cooldown / time stop | Trades | Win rate | Net | Commissions | Max DD |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 0.5 ATR | 3R | 20 / 90 | 151 | 28.5% | -8.49% | 143,723.84 | 8.66% |
| 2.0 ATR | 5R | 40 / 120 | 85 | 48.2% | +4.08% | 85,933.11 | 1.68% |
| 3.0 ATR | 4R | 30 / 120 | 79 | 54.4% | +4.67% | 80,027.70 | 1.46% |
| **2.5 ATR** | **6R** | **60 / 150** | **68** | **55.9%** | **+6.43%** | **69,560.32** | **1.22%** |
| 3.0 ATR | 6R | 60 / 150 | 64 | 57.8% | +7.31% | 65,971.08 | 1.11% |

The last row is the best of the five and it is not the one shipped. A 3 ATR stop
under a one-bar pattern is a very wide stop, and one number being best on one
synthetic catalogue is not evidence that it is better; the shipped configuration is
the middle of the region, where the result does not depend on a fine choice.
