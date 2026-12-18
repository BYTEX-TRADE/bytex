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
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

`startPrice = 50000`, `seed = 7`, 20,000 one-minute bars, covering 2025-01-01T00:01Z to
2025-01-14T21:20Z (`examples/Bytex.Examples/TestData.cs`, `RandomWalkBars`).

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
| Iterations | 25,000 |
| Orders | 410 |
| Positions | 102 (all closed) |
| Win rate | 47.1% (48 winners, 54 losers) |
| Average hold | 1 h 36 m |
| Ending balance | 100,146.66 USDT from 100,000.00 |
| Realised P&L | +146.66 USDT (+0.15%) |
| Commissions | 20,348.12 USDT |
| Max drawdown | 4,141.01 USDT (4.08%) |
| Profit factor | 1.01 |
| Expectancy | +1.44 USDT per trade |

The honest reading: **gross of fees the rule makes about 20,500 USDT in two weeks, and it
pays 20,348 USDT to do it.** On this instrument a round trip costs 0.2% of notional, and 102
round trips on positions sized to risk 1% is enough turnover to give the whole edge to the
exchange. The win rate and profit factor say the entry itself is not the problem; the
turnover is. The obvious next move is a wider stop (which shrinks size) or a longer hold
before the entry is allowed, and both are parameter changes this document already exposes.

That is the finding worth publishing. A strategy that shows +0.15% is more useful to a
reader than one that shows a backtest-shaped number and hides what it cost.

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
