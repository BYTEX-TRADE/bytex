# VWAP pullback in a trending market

A long-only pullback entry for BTC/USDT: buy a dip to the rolling VWAP only while the
market is trending, then let a structural stop, a 3R target, a breakeven trail and a time
stop decide the exit. The point of the entry is not a new indicator; it is the combination
of a regime filter, a structural stop and a risk layer that a live node can actually run.

## The idea

Trends pull back to the volume-weighted average price and then continue. Buying every dip
loses, because most dips are the start of a downtrend, so the entry is gated on three
things being true at the same time:

1. price is **below the rolling VWAP** (the pullback),
2. price has stayed below it for **2 consecutive bars** (the pullback is holding, not a
   single wick through the line),
3. the market is **trending**: ADX(14) is above 25 and price is above its 200-bar EMA.

Only then does the strategy buy. The stop is structural, under the lowest low of the last
10 bars, so the risk the sizing rule measures is the risk the chart actually shows.

## Market, data and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, cash account, 0.1% maker and 0.1% taker).
- Candle series: 1-minute bars, `last` price.
- Data: **generated, not archived.** The engine's own example generator writes a seeded
  random walk, so the run is reproducible byte for byte on any machine:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes instrument `bx-market:v2/SIM/BTCUSDT` and 20,000 one-minute bars to `./catalog`
with `startPrice = 50000` and `seed = 7` (see `examples/Bytex.Examples/TestData.cs`,
`RandomWalkBars`). The window the run covers is 2025-01-01T00:01Z to 2025-01-14T21:20Z.
No external data is needed, so a reviewer can reproduce every figure below with the two
commands in *Reproduce the run*.

## Rules

| | |
| --- | --- |
| Entry | close below the 240-bar VWAP for 2 bars, ADX(14) > 25, close > EMA(200) |
| Size | 1% of balance risked between entry and the 10-bar low |
| Stop | lowest low of the previous 10 bars |
| Target | 3R |
| Trail | stop to breakeven once 1R is reached |
| Time stop | 90 bars |
| Account guards | one position at a time, 2% daily loss cap, 12-bar cooldown after a loss |

Parameters are exposed on the document (`vwapPeriod`, `trendPeriod`, `adxFloor`,
`confirmBars`, `riskPct`, `timeStop`) so a sweep can vary them without editing the graph.

## Reproduce the run

From the repository root, with the catalog written as above:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/daarrkkyy1261-svg-vwap-band-fade/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/daarrkkyy1261-svg-vwap-band-fade/backtest.json --output ./reports
```

The run was made on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` with
`backtest.json` exactly as committed (it pins `confirmBars = 2`, `adxFloor = 25` through
`parameterOverrides`). `result.json` in this directory is the engine's own output for that
run.

## What the run says

| Figure | Value |
| --- | --- |
| Iterations | 25,000 |
| Orders | 83 |
| Positions | 23 (all closed) |
| Win rate | 52.2% (12 winners, 11 losers) |
| Average hold | 54 minutes |
| Ending balance | 99,457.78 USDT from 100,000.00 |
| Realised P&L | -542.22 USDT (-0.54%) |
| Commissions | 4,539.64 USDT |
| Max drawdown | 2,259.45 USDT (2.26%) |
| Profit factor | 0.86 |
| Expectancy | -23.57 USDT per trade |

The honest reading: **the rule set is gross-positive and the fees decide it.** Gross P&L
before commissions is about +4,000 USDT over 23 round trips; at 0.1% a side on a position
sized to risk 1% against a tight 10-bar stop, commissions are 4,539 USDT, and the run ends
542 USDT down. That is the finding worth publishing rather than hiding: on an instrument
that charges 10 bps a side, a pullback entry with a tight structural stop has to win more
than half its trades by a wider margin than this one does to survive its own turnover.
Widening the stop (a 30-bar low instead of 10) cuts size and fees by roughly two thirds and
is the first thing to try in a sweep.

Two other things the run shows, both of which a reviewer can see in `result.json`:

- The 2% daily loss cap and the cooldown never bind in this window, because no day loses 2%.
  They are there for the days that do.
- On the seeded walk, requiring the pullback to hold 2 bars instead of 1 moved the run from
  18 positions at a 44% win rate to 23 positions at 52%: the later, confirmed entry trades
  less often per setup but takes a different, better price when it does.

## Why this is not one of the shipped examples with new numbers

`ema-cross` is a crossover with no risk layer, `breakout-retest` buys strength and targets
2R, `support-bounce` buys a held range low. This one is a pullback in a confirmed trend
with a VWAP reference, a structural stop that the sizing rule reads, a breakeven trail
after 1R and three account-level guards (max positions, daily loss, cooldown) that the
shipped examples do not use. It runs the same document in backtest, sandbox and live.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document (version 2 format) |
| `backtest.json` | the runnable backtest configuration, catalog path and parameter overrides |
| `result.json` | the engine's JSON result for that configuration |
