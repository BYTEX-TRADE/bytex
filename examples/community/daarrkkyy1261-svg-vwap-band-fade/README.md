# VWAP pullback in a trending market

A long-only pullback entry for BTC/USDT: buy a dip to the rolling VWAP only while the market
is trending, then let a structural stop, a 3R target, a breakeven trail and a time stop decide
the exit.

## The idea

Trends pull back to the volume-weighted average price and then continue. Buying every dip
loses, because most dips are the start of a downtrend, so the entry is gated on three things
being true at the same time:

1. price is **below the rolling VWAP** (the pullback),
2. price has stayed below it for **2 consecutive bars** (the pullback is holding, not a single
   wick through the line),
3. the market is **trending**: ADX(14) is above 25 and price is above its 200-bar EMA.

Only then does the strategy buy. The stop is structural, under the lowest low of the last 10
bars, so the risk the sizing rule measures is the risk the chart actually shows.

## Market, data and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, cash account, 0.1% maker and 0.1% taker).
- Candle series: 1-minute bars, `last` price.
- Data: **generated, not archived**, by the engine's own example project:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-a3 5000
```

That writes `bx-market:v2/SIM/BTCUSDT` and 5,000 one-minute bars with `startPrice = 50000` and
`seed = 7` (see `examples/Bytex.Examples/TestData.cs`, `RandomWalkBars`), covering
2025-01-01T00:01Z to 2025-01-04T11:20Z.

**Write it into a directory that does not exist yet.** `write-sample-catalog` appends to a
catalog that is already there, so a second run into the same directory gives a longer series and
different figures. Every number below comes from one write into a clean `./catalog-a3`.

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

Parameters are exposed on the document (`vwapPeriod`, `trendPeriod`, `adxFloor`, `confirmBars`,
`riskPct`, `timeStop`), and `backtest.json` pins `confirmBars = 2` and `adxFloor = 25` through
`parameterOverrides`, which is exactly what the committed run used.

## Reproduce the run

From the repository root, with the catalog written once as above:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/daarrkkyy1261-svg-vwap-band-fade/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/daarrkkyy1261-svg-vwap-band-fade/backtest.json --output ./reports
```

The run was made on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, and a second run of
the same configuration against the same catalog reproduces every figure exactly.

`result.json` here is that run's engine output with one change: the `equityCurves` samples are
kept at every tenth point so the file can be committed through the GitHub web upload. Every other
array - currencies, orders, fills, positions, trades, accounts - is complete and unmodified, and
the command above writes the full file with every sample.

## What the run says

| Figure | Value |
| --- | --- |
| Iterations | 5,000 |
| Orders | 30 |
| Positions | 7 (all closed) |
| Win rate | 42.9% (3 winners, 4 losers) |
| Average hold | 1 h 6 m |
| Ending balance | 99,169.99 USDT from 100,000.00 |
| Realised P&L | -830.01 USDT (-0.83%) |
| Commissions | 1,387.89 USDT |
| Max drawdown | 1,256.00 USDT (1.25%) |
| Profit factor | 0.33 |
| Expectancy | -118.57 USDT per trade |

The honest reading: **the fees decide it.** Gross P&L before commissions is +557.88 USDT over
seven round trips; at 0.1% a side on a position sized to risk 1% against a tight 10-bar stop,
commissions are 1,387.89 USDT, and the run ends 830.01 USDT down. Seven round trips is a small
sample: the same document runs unchanged on a longer catalog, and the command above takes a bar
count as its second argument. That is the finding worth publishing rather than hiding: on an instrument that charges 10
bps a side, a pullback entry with a tight structural stop has to win more than half its trades
by a wider margin than this one does to survive its own turnover. Widening the stop (a 30-bar
low instead of 10) cuts size and fees by roughly two thirds and is the first thing to try in a
sweep.

One more thing the run shows, visible in `result.json`: the 2% daily loss cap and the cooldown
never bind in this window, because no day loses 2%. They are there for the days that do.

## Why this is not one of the shipped examples with new numbers

`ema-cross` is a crossover with no risk layer, `breakout-retest` buys strength and targets 2R,
`support-bounce` buys a held range low. This one is a pullback in a confirmed trend with a VWAP
reference, a structural stop that the sizing rule reads, a breakeven trail after 1R and three
account-level guards (max positions, daily loss, cooldown) that the shipped examples do not use.
It runs the same document in backtest, sandbox and live.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document (version 2 format) |
| `backtest.json` | the runnable backtest configuration, catalog path and parameter overrides |
| `result.json` | the engine's JSON result for that configuration |
