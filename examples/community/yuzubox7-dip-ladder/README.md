# RSI dip ladder

The first small buy on an oversold RSI, then a ladder of safety orders underneath
it: each a further step from the entry than the last and each larger, so the
average entry ends up where the dip bottomed rather than where it started. It is
the shape most crypto dip-buying bots have, written as a document so the part
that decides the outcome - what the ladder is allowed to become - is in the file
and not in a bot's settings panel.

## Why a ladder, and why this one is capped

A single dip entry is a coin flip on when the dip ends. A ladder turns that into
a bet on *where* it ends: with two safety orders at 1 ATR and 2.5 ATR below the
entry, at 1.5x and 2.25x the first size, the position's average is pulled down
quickly while the exposure grows more slowly than a plain doubling would.

The two numbers that keep that from becoming a way to lose an account are in the
document, not in the default:

- `safetyOrders` caps the ladder at 2 adds, and `maxTotalSize` caps what the
  whole ladder may hold at 0.5 BTC whatever the sizes work out to.
- `stopATR` is a wide worst-case stop at 4 ATR below the entry, and
  `timeStopBars` takes the position off after 240 bars, so a dip that becomes a
  trend ends the trade instead of feeding it.

## The graph

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
| `rsi` | `ind.rsi` (`rsiPeriod`) | the dip measure |
| `atr` | `ind.atr` (14) | the step unit and the stop distance |
| `dip` | `cond.compare` (RSI < `dipLevel`) | the trigger |
| `buy` | `act.order` (market, buy, `firstSize`) | the first order |
| `ladder` | `act.dca` (`safetyOrders`, `firstStep`, `stepScale`, `volumeScale`, `maxTotalSize`) | the safety orders, anchored on the entry fill |
| `recovered` | `cond.compare` (RSI > `exitLevel`) | the exit |
| `exit` | `act.close` | close the whole ladder at once |
| `protect` | `risk.exit` | wide ATR stop, time stop |

The ladder is armed by the same condition that fires the entry and is cancelled
when the position closes, which is what keeps it from outliving the trade it was
built for.

## Parameters

| Name | Default | Meaning |
| ---- | ------- | ------- |
| `rsiPeriod` | 14 | RSI period |
| `dipLevel` | 30 | oversold level that fires the first buy |
| `exitLevel` | 55 | RSI level that closes the ladder |
| `safetyOrders` | 2 | how many adds the ladder may place |
| `firstStepATR` | 1 | first add, in ATR below the entry |
| `stepScale` | 1.5 | each further add is this many times further out |
| `volumeScale` | 1.5 | each further add is this many times larger |
| `firstSize` | 0.1 | first order, in BTC |
| `maxTotalSize` | 0.5 | most the ladder may hold, in BTC |
| `stopATR` | 4 | worst-case stop, in ATR below the entry |
| `timeStopBars` | 240 | take the position off after this many bars |

## Reproduce the run

Engine: BYTEX `0.11.0` (source at commit `a0e400c3438e29dd0839bca6b081491c097606b2`).
From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuzubox7-dip-ladder/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuzubox7-dip-ladder/backtest.json --output ./reports
```

`result.json` is the `reports/dip-ladder-sample/result.json` that run writes,
copied unchanged. Same generator, same seed, same 5000 minute bars as every other
entry here, so the run is deterministic.

## What the run produced

`SIM` cash account, `1 000 000 USDT` and `10 BTC` to start, 10 bp maker and taker,
`barExecution: ohlcPath`.

| Figure | Value |
| ------ | ----- |
| Bars processed | 5 000 (`2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) |
| Orders / positions | 131 orders, 22 closed positions, 0 open |
| Win rate | 59.1 % (13 winners, 9 losers) |
| Net P&L (USDT) | −62.08144 USDT, of which 251.65669 USDT of commissions |
| Max drawdown | 91.3273973 USDT (0.00913 %) |
| Profit factor | 0.3946 |
| Expectancy | −2.8219 USDT per trade |

## The honest part

This one loses money on the sample catalog, and the way it loses is the reason it
is worth reading: **59 % of its trades win and it still ends down**, because the
nine losers are the ones the ladder had grown into. That is the trade the safety
orders are making - a higher hit rate for a worse tail - and no win rate should
be read without the profit factor beside it.

The sample data is a seeded random walk, so there is no dip structure to buy and
nothing here says the mechanism has an edge on real markets. What it does show is
that `act.dca` places, sizes and cancels the ladder as the document describes,
that `maxTotalSize` holds across the adds, and that the time stop is what ends
the trades the stop never reached.
