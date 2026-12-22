# Opening drive continuation

A long-only intraday rule for BTC/USDT: once price has held above the session open for ten
bars in a trending tape, take the continuation, and manage it with a structural stop, a 2R
target, a breakeven trail and a time stop.

## The idea

The open of a session is the price the whole day is measured against. When price holds above
it rather than chopping across it, buyers are in control and the rest of the session tends to
continue in that direction. The failure mode is the day that opens, pokes above and slides
back, so the entry waits for ten consecutive closes above the session open, and only takes the
trade while ADX says the tape is trending rather than ranging.

The session open is a fixed reference for the whole session, which is what makes this rule
testable: it does not move with the price the way a rolling high does.

## Market, data and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, cash account, 0.1% maker and taker).
- Candle series: 1-minute bars, `last` price; the session boundary is 00:00 UTC.
- Data: **generated, not archived** - the engine's own seeded random walk, so a reviewer
  reproduces every figure with the two commands below:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-b 10000
```

`startPrice = 50000`, `seed = 7`, 10,000 one-minute bars, covering 2025-01-01T00:01Z to
2025-01-07T22:40Z (`examples/Bytex.Examples/TestData.cs`, `RandomWalkBars`). The directory is
`./catalog-b` so it can sit beside the catalog another entry generated.

**Write it into a directory that does not exist yet.** `write-sample-catalog` appends to a
catalog that is already there, so a second write into the same directory gives a longer series
and different figures. Every number below comes from one write into a clean `./catalog-b`.

## Rules

| | |
| --- | --- |
| Entry | ten consecutive closes above the session open, ADX(14) > 28, inside the 00:10-20:00 UTC window |
| Size | 1% of balance risked between entry and the 20-bar low |
| Stop | lowest low of the previous 20 bars |
| Target | 2R |
| Trail | stop to breakeven once 1R is reached |
| Time stop | 120 bars |
| Account guards | one position at a time, 2% daily loss cap, 10-bar cooldown after a loss |

Parameters exposed on the document: `confirmBars`, `adxFloor`, `stopLookback`, `riskPct`,
`timeStop`. `backtest.json` pins `confirmBars = 10` and `adxFloor = 28` through
`parameterOverrides`.

## Reproduce the run

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/daarrkkyy1261-svg-session-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/daarrkkyy1261-svg-session-breakout/backtest.json --output ./reports
```

Run on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. `result.json` here is the
engine's own output for that run.

## What the run says

| Figure | Value |
| --- | --- |
| Iterations | 10,000 |
| Orders | 192 |
| Positions | 44 (all closed) |
| Win rate | 52.3% (23 winners, 21 losers) |
| Average hold | 1 h 38 m |
| Ending balance | 106,266.64 USDT from 100,000.00 |
| Realised P&L | +6,266.64 USDT (+6.27%) |
| Commissions | 8,989.06 USDT |
| Max drawdown | 1,875.06 USDT (1.84%) |
| Profit factor | 2.04 |
| Expectancy | +142.42 USDT per trade |

The honest reading: the rule keeps +6,266 USDT and pays 8,989 USDT in commissions to do it,
so gross of fees it made about 15,200 USDT in a week on 44 round trips. The win rate and the
2.04 profit factor say the entry itself is doing the work; the fee bill says turnover is
where the next improvement is, and a wider stop (which shrinks size) is the first lever this
document already exposes.

Two caveats a reader should apply. The window is one week of a seeded random walk, not a
market, so the return is not evidence that the rule makes money in the world; it is evidence
that the rule runs, trades and is reproducible. And the Sharpe of 12.6 is an artefact of a
seven-day sample, not a claim.

## Why it is not one of the shipped examples with new numbers

`ema-cross` is a crossover with no risk layer; `breakout-retest` buys a 20-bar range break and
targets 2R; `support-bounce` buys a held range low. This one anchors on the session open - a
reference that does not move with price - requires a ten-bar hold, and gates the entry on a
trend reading and a time-of-day window before the position is opened at all. The risk layer
(daily loss cap, cooldown, one position, time stop) is used the way a live node would use it.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document (version 2 format) |
| `backtest.json` | the runnable backtest configuration |
| `result.json` | the engine's JSON result for that configuration |
