# RSI dip ladder

The first small buy on an oversold RSI, then a ladder of safety orders underneath
it: each a further step from the entry than the last and each larger. Here that
is two adds of 0.010 BTC at 1 ATR and 0.015 BTC at 1.5 ATR below the 0.1 BTC
entry. It is the shape most crypto dip-buying bots have, written as a document
so the part that decides the outcome - what the ladder is allowed to become - is
in the file and not in a bot's settings panel.

## Why a ladder, and why this one is capped

A single dip entry is a coin flip on when the dip ends. A ladder turns that into
a bet on *where* it ends. With this document the ladder is small: `act.dca`
reads `firstSize` as a multiple of the opening position, so the two adds are
0.1 × 0.1 BTC = 0.010 BTC and 0.010 × 1.5 = 0.015 BTC - 10 % and 15 % of the
0.1 BTC first order - at 1 ATR and 1.5 ATR below the entry fill (`stepScale`
multiplies the previous step's distance, `volumeScale` the previous size). When
both adds fill the position reaches 0.125 BTC and its average entry moves down by
about 0.26 ATR.

The two numbers that keep that from becoming a way to lose an account are in the
document, not in the default:

- `safetyOrders` caps the ladder at 2 adds, and `maxTotalSize` caps what the
  whole ladder may hold at 0.5 BTC whatever the sizes work out to. In this run
  the ladder tops out at 0.125 BTC (0.100 + 0.010 + 0.015), so the cap never
  binds.
- `stopATR` is a wide worst-case stop at 4 ATR below the entry, and
  `timeStopBars` takes the position off after 240 bars, so a dip that becomes a
  trend ends the trade instead of feeding it. In this run the time stop never
  triggered (the longest trade lasted 37 bars) and the 4 ATR stop closed one
  trade.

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
| `protect` | `risk.exit` | wide ATR stop, +100% limit target, time stop |

The ladder is armed by the same condition that fires the entry and is cancelled
when the position closes, which is what keeps it from outliving the trade it was
built for. `protect` also carries a fixed `target` of 100 % - a sell limit at
twice the entry fill. None of the 22 targets filled in this run; all were
canceled when their position closed.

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
| `firstSize` | 0.1 | first order, in BTC; the same parameter feeds `act.dca`, where it is a multiple of the opening position (0.1 × 0.1 = 0.010 BTC first add) |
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

Order flow behind those numbers: 131 orders - 22 market buy entries (0.1 BTC
each), 44 buy limit safety orders (22 × 0.010 BTC at 1 ATR and 22 × 0.015 BTC at
1.5 ATR; 18 filled, 26 canceled), 22 stop-market sell orders (1 filled, 21
canceled), 22 +100% limit sell targets (all 22 canceled) and 21 market sell exits
(RSI recovery; the 22nd position closed on the stop). The first entry filled at
49883.03 (V-1) and placed its adds at 49816.93 (V-2) and 49783.89 (V-3) and its
+100% target at 99766.06 (V-5).

## The honest part

This one loses money on the sample catalog, and the way it loses is the reason it
is worth reading: **59 % of its trades win and it still ends down**. The split by
how the ladder filled makes that plain: all 7 trades where both adds filled
(0.125 BTC) lost, together −97.75 USDT; the 4 trades where one add filled all won
(+12.29 USDT); and the 11 trades where no add filled netted +23.38 USDT (9
winners, 2 losers). The full-ladder trades are the ones that paid for the hit
rate - the safety orders buy a higher chance of a small win for a worse tail -
and no win rate should be read without the profit factor beside it.

The sample data is a seeded random walk, so there is no dip structure to buy and
nothing here says the mechanism has an edge on real markets. What it does show is
that `act.dca` places, sizes and cancels the ladder as the document describes:
two adds of 0.010 and 0.015 BTC at 1 and 1.5 ATR below the entry, canceled with
the position, with 18 of the 44 add orders filled across the 22 trades. The
`maxTotalSize` cap (0.5 BTC) and the 240-bar time stop never bound in this run -
peak position 0.125 BTC, longest trade 37 bars; one trade closed on the 4 ATR
stop (0.125 BTC at 49602.42) and the other 21 on the RSI exit. The 22 +100 %
limit targets never filled and were canceled when their positions closed.
