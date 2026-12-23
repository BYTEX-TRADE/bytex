# Round-number bid

Market: `SIM/BTCUSDT` spot, 1-minute candles, last price. Long only. JSON strategy document (version 2).

## The idea

Traders and bots leave a lot of resting orders just around round prices, and bids tend to sit a little
*above* a round number rather than exactly on it (Osler, 2003, "Currency orders and exchange rate
dynamics", Journal of Finance). This strategy joins that queue: when the price drifts down close to the
round number under it, it rests a limit buy a few dollars above that number, and gives the bid only a
few bars to fill. Once filled it holds for a fixed take-profit or a fixed stop.

Other entries trade round numbers too (#1321, #2198, #2452, #2535, #2602, #3429). The ones I read wait for a signal at
the level first, such as a rejection candle, a reclaim or a second touch; #3429 then rests a ladder. This one needs no
such signal, only that the price is close: it rests a limit order at a computed level and is filled only if the price
comes to it.

## Rules

| Part | Rule |
| --- | --- |
| Round number | `level.round` on the close, step `step` (default 250 USDT) |
| Arm | close minus the round number under it is less than `arm` (60 USDT) |
| Entry | limit buy at that round number plus `front` (5 USDT), good till cancelled, only when flat |
| Unfilled bid | cancelled after `cancelBars` (15) bars |
| Stop | `stopPct` (0.25 %) under the fill price |
| Target | `targetPct` (0.45 %) over the fill price, which with the defaults ends a little before the next round number up |
| Size | `sizePct` (0.25 %) of the free USDT balance per trade, about 0.05 BTC (2,500 USDT) |
| Trail | off (set explicitly; see the note below) |

Costs: the sample instrument charges 0.1 % per fill, maker or taker, so a round trip costs 0.2 % of the
position (about 5 USDT on 2,500). A limit order is filled at its price whenever a candle trades through it.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the version 2 strategy document |
| `backtest.json` | the run configuration below |
| `result.json` | `result.json` written by the Engine for exactly that run |
| `stretches.json`, `stretches_USDT.csv` | the same configuration over ten 5,000-candle stretches of a 50,000-candle catalog, and the table the Engine wrote for it |

## Reproduce

Engine 1.0.1. The committed `result.json` was produced on `main` at `9a6856b` and rerun on `main` at `0cc833d`
(23 Dec 2026), where it is identical apart from `runStarted`, `runFinished` and `elapsedSeconds`. From the
repository root:

```sh
# 1. check the document (add --catalog ./catalog after step 2 for the instrument and data checks)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-round-number-bid/strategy.json

# 2. synthetic catalog: SIM/BTCUSDT, 5,000 one-minute candles, seed 7, start price 50,000
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. run it
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sireadell-round-number-bid/backtest.json --output ./reports
```

Both validations report `valid (0 warnings)`. The Engine writes `reports/sireadell-round-number-bid/result.json`;
rerunning gives the same figures.

## Result (USDT)

Data: seed 7, 5,000 candles from 2025-01-01T00:01Z to 2025-01-04T11:20Z. Venue `SIM`, cash account,
1,000,000 USDT and 10 BTC to start, 0.1 % fee per fill.

| Figure in `result.json` | Value |
| --- | --- |
| `totalOrders` | 377 |
| `fills` | 245 (166 maker, 79 taker) |
| `trades.totalPositions` | 123 (122 closed, 1 still open at the end) |
| `trades.winners` / `losers` | 64 / 58 |
| `currencies[USDT].totalPnl` | -254.34 (-0.03 %) |
| `currencies[USDT].totalCommissions` | 612.76 |
| `currencies[USDT].maxDrawdown` | 266.21 (0.03 %) |
| `currencies[USDT].profitFactor` | 0.61 |
| Last point of `equityCurves.USDT` | 999,745.66 (start plus `totalPnl`) |

The ending USDT balance (997,245.49) is lower than start plus PnL because the last position is still
open and its cost sits in BTC (`currencies[BTC].endingBalance` 10.043463).

**Read it honestly: this run loses money, and only because of fees.** Before commissions the trades made
+358.43 USDT, then paid 612.76 USDT in fees.

## Robustness: ten stretches of the generator

One 5,000-candle run is one draw. `stretches.json` runs the unchanged configuration over ten consecutive,
non-overlapping 5,000-candle stretches of seed 7's 50,000-candle series, each from the same starting balance:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-50k 50000
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/sireadell-round-number-bid/stretches.json
```

The Engine writes `reports/stretches/stretches_USDT.csv` (committed here as `stretches_USDT.csv`) and one
`result.json` per stretch under `reports/stretches/`. Stretch 1 is the submitted run, candle for candle, and
reproduces its figures exactly. The generator draws every candle independently, so the stretches are ten fresh
samples of the same market. They are not ten seeds, because the sample command has no seed option.

| Stretch | Positions closed | Win rate | Before fees | Fees | Net | Max drawdown |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 (submitted) | 122 | 52.5 % | +358.43 | 612.76 | -254.34 | 266.21 |
| 2 | 142 | 51.4 % | +396.01 | 712.78 | -316.76 | 331.17 |
| 3 | 148 | 44.6 % | +238.31 | 742.51 | -504.20 | 528.04 |
| 4 | 151 | 51.7 % | +421.20 | 755.32 | -334.11 | 422.47 |
| 5 | 157 | 56.1 % | +558.67 | 785.45 | -226.78 | 292.41 |
| 6 | 157 | 52.9 % | +474.08 | 787.82 | -313.73 | 330.83 |
| 7 | 159 | 52.8 % | +477.39 | 797.81 | -320.42 | 333.75 |
| 8 | 161 | 49.1 % | +377.52 | 807.69 | -430.17 | 481.38 |
| 9 | 157 | 54.1 % | +501.06 | 787.88 | -286.82 | 313.64 |
| 10 | 158 | 46.2 % | +289.77 | 792.52 | -502.76 | 513.02 |
| **All** | **1,512** | | **+4,092.44** | **7,582.54** | **-3,490.10** | |

USDT. "Before fees" is `totalPnl + totalCommissions` from each stretch's `result.json`. The other columns are
read directly from it. One continuous 50,000-candle run instead of ten separate ones ends at -3,470.63 USDT after
7,563.44 USDT of fees (1,515 positions).

What this shows, and what it does not:

- **The result is stable.** It is positive before fees and negative after fees in all ten stretches, and no
  stretch's drawdown reaches 530 USDT on a 1,000,000 USDT account. The small size and the fixed stop do that.
- **The gross is the generator's drift, not the round-number effect.** The sample generator is a random walk
  with an upward drift of 0.004 % a minute and no order book, so nothing in it gathers at round prices. A long
  position of about 2,500 USDT held for the average 26.6 minutes collects about 2.66 USDT of drift. Over the 122
  positions of stretch 1 that is about 324 USDT of its 358. The idea itself can only be tested on real prices,
  where resting orders do gather at round numbers.
- **Fees decide it.** Before fees the ten stretches made 54 % of what they paid in fees, so on this data the
  strategy would break even at about 0.054 % per fill. Binance's base spot fee is 0.1 % (0.075 % when fees are
  paid in BNB). Only higher-volume tiers are below that.

## Notes from building it

- `risk.exit` trails the stop to breakeven after 1R even when the `trail` object is left out, so this
  document sets `"trail": { "enabled": false }` on purpose.
- With a much larger size (about 20 % of the balance), the protective stop filled only part of the
  position, the rest was left with no stop, and the strategy never traded again. The small default size
  avoids that.
