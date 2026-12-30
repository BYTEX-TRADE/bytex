# Failed breakdown reclaim (turtle soup)

A long-only mean-reversion strategy written as a Bytex strategy document (JSON, no C#).
It buys the bar that **pierces below the recent range low and closes back above it** while
momentum is still cool, then protects the trade with a stop under the range low and a 1.5R target.

Market: `SIM/BTCUSDT` spot, 1-minute bars, last price.
Engine commit used for the figures below: `a0e400c` (bytex 0.11.0 line).

## Trading idea

A range low is where stop orders tend to sit. When price pokes under it and closes back
inside the range on the same bar, the break has failed and the same crowd is now trapped
short. The strategy takes the long side of that failure instead of chasing the break.

It is deliberately the opposite of a breakout entry, and it is not a parameter variation of
the existing `breakout-retest` or `support-bounce` examples: the trigger needs the pierce and
the reclaim **on the same bar**, and the stop is anchored to the range low it just failed to
break.

## Rules

| Element | Rule |
| --- | --- |
| Range | Lowest low of the previous `lookback` bars (current bar excluded) |
| Pierce | Current bar's `low` < range low |
| Reclaim | Current bar's `close` > range low |
| Filter | RSI(14) < `rsiCap` (45) — the reclaim must not already be a strong momentum bar |
| Entry | Buy at market, only when flat |
| Size | Risk `riskPct` (0.5%) of equity per trade. Sizing reference is the **range low** (`range:low`, wired to the order's `stop` input): quantity = free USDT balance × `riskPct`% ÷ (entry price − range low). No ATR buffer is part of this distance. |
| Protective stop (exit) | Anchored at the same range low and moved below it by the separate protective offset `stopBufferAtr` × ATR(14): range low − `stopBufferAtr` × ATR(14). This offset belongs to the exit stop only, not to sizing. |
| Target | `targetR` (1.5R), where 1R is the entry-to-protective-stop distance (entry − buffered stop) |
| Trail | After 1R (same entry-to-protective-stop R), stop to breakeven |
| Exit | Stop, target, or protective trail; the cycle restarts when the position closes |

**Sizing reference vs protective offset.** These are two separate inputs. The `buy` (`act.order`)
node has `range:low → buy:stop`, and `riskPercent` sizing reads that `stop` input, so the position
is sized against the unbuffered range low. The `protect` (`risk.exit`) node takes the same
`range:low` as its `stopLevel` anchor and applies its own `offset` of `stopBufferAtr` × ATR(14);
that offset only places the protective stop and sets R for the target and the trail, and does not
change the order quantity. (The order's `atr` port is wired, but the order has no `offset`, so it
has no effect on the order.) Because the buffered stop sits slightly farther away than the sizing
distance, a stop-out at the protective stop can cost slightly more than `riskPct`% of equity — the
extra is the `stopBufferAtr` × ATR(14) buffer times the position size.

Parameters live at the top of `strategy.json` and are all overridable through `backtest.json`.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | Engine strategy document, version 2 format |
| `backtest.json` | Runnable backtest configuration (venue, data, document path, balances) |
| `result.json` | `result.json` written by the Engine for exactly the run described below |

## Reproduce the run

Data is generated, not bought: `examples/Bytex.Examples` writes a synthetic random walk with a
fixed seed, so anyone can rebuild the same bars.

```sh
# 1. build
dotnet build

# 2. synthetic catalog: SIM/BTCUSDT, 5,000 one-minute bars, seed 7, start price 50,000
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. validate the document exactly as CI does
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/remtion-turtle-soup-reclaim/strategy.json

# 4. run the backtest (paths in backtest.json are relative to the repository root)
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/remtion-turtle-soup-reclaim/backtest.json --output ./reports
```

The Engine writes `reports/remtion-turtle-soup-reclaim/result.json`; that file is the submitted
`result.json` in this directory.

Run settings: `SIM` cash account, starting balances `1,000,000 USDT` and `10 BTC`, maker and
taker fee 0.1% (the venue's default), market entries filled as taker, no parameter overrides,
data seed 7, 5,000 bars from 2025-01-01T00:01Z to 2025-01-04T11:20Z.

## Figures a reviewer can check

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 in 0.53 s |
| Orders / positions | 77 orders, 20 positions (19 closed, 1 open at the end) |
| Win rate | 52.6% (10 winners, 9 losers) |
| Balances | USDT 1,000,000.00 → 768,855.24 · BTC 10 → 13.939275 · 1 open position |
| Engine-reported USDT P&L / return | −4,541.47 USDT / −0.454147% |
| Realised / unrealised | −4,317.95 / −223.51 USDT |
| Commissions | 39,457.94 USDT |
| Max drawdown | 21,933.40 USDT (2.18%) |
| Profit factor / expectancy | 0.69 / −221.67 USDT per trade |

**Read the result honestly: this run loses money.** Two things drive it. The synthetic series is a
seeded random walk — it has no range structure to revert from, so the pattern fires on noise — and
the strategy pays 0.1% taker fees on both sides of every round trip, which is 39,458 USDT across
77 orders. A 52.6% win rate cannot pay that. The entry logic is what is being submitted, not a
claim of edge: on data with real liquidity pockets the same document can be re-run by swapping the
catalog, and the fees, fill model and sizing stay the engine's, not the strategy's.

What the run does show is that the document is wired correctly end to end: it validates with zero
warnings, it takes 20 trades, its stop and target are anchored to the range low, and it reproduces
the same figures on every run.
