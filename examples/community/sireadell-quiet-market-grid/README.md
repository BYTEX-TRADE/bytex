# Quiet-market grid

Market: `SIM/BTCUSDT` spot, 1-minute candles, last price. Long only. JSON strategy document (version 2).

## The idea

Grids make money in a range and lose it in a trend. So this one is only allowed to run while the market
is quiet. It arms once ADX has stayed under a ceiling for several bars, lays a small buy grid under the
price sized from ATR, and stands down the moment ADX climbs over a higher line or the daily loss limit is
hit. When it stands down, it sells whatever it bought at market, so a trend that starts while the grid is
working cannot leave it holding inventory.

The two ADX lines (arm under 20, stand down over 25) give it hysteresis, so it does not flicker on and off
around one value. #527 and #2739 also gate an `act.grid` on the market regime. #527 spans a regression channel and
#2739 the high and low of the last 120 bars; this grid sits wholly under the price, from 0.5 to 3 ATR below the close
when it arms, after 10 quiet bars in a row.

## Rules

| Part | Rule |
| --- | --- |
| Quiet | `ind.adx` (14) under `adxMax` (20) for `quietBars` (10) bars in a row |
| Stand down | ADX over `adxExit` (25), or `risk.dailyLoss` (100 USDT) no longer ok |
| Grid range | from close minus `depthAtr` (3) ATR to close minus `gapAtr` (0.5) ATR, fixed when it arms |
| Grid | `levels` (5) buy levels, `profitPerGrid` (0.1 %) take-profit per level, `sizePerLevel` (0.01 BTC), post-only, good till cancelled |
| Exit | on stand down, `act.close` sells the whole position at market |

Costs: the sample instrument charges 0.1 % per fill, maker or taker. A level's round trip costs 0.2 %, twice
its 0.1 % take-profit, so a level that reaches its target still loses about 0.1 % of 500 USDT. The grid can only
make money when the price rises between buying a level and standing down.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-quiet-market-grid/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sireadell-quiet-market-grid/backtest.json --output ./reports
```

Validation reports `valid (0 warnings)`, with or without `--catalog ./catalog`. The Engine writes
`reports/sireadell-quiet-market-grid/result.json`; rerunning gives the same figures.

## Result (USDT)

Data: seed 7, 5,000 candles from 2025-01-01T00:01Z to 2025-01-04T11:20Z. Venue `SIM`, cash account,
1,000,000 USDT and 10 BTC to start, 0.1 % fee per fill.

| Figure in `result.json` | Value |
| --- | --- |
| `totalOrders` | 741: 490 grid limits filled, 162 cancelled, 61 refused by the venue, 28 market closes |
| `fills` | 518 (490 maker, 28 taker) |
| `trades.totalPositions` | 95, all closed |
| `trades.winners` / `losers` | 10 / 85 |
| `currencies[USDT].totalPnl` | -186.22 (-0.02 %) |
| `currencies[USDT].totalCommissions` | 293.97 |
| `currencies[USDT].maxDrawdown` | 187.79 (0.02 %) |
| `currencies[USDT].profitFactor` | 0.12 |
| `currencies[USDT].endingBalance` | 999,813.78; BTC back at 10.000000 |

The 61 refused orders are post-only limits that would have crossed the book when they were placed ("post-only
order would have crossed the book" in the run log): the venue refuses them rather than fill them as taker.

**Read it honestly: this run loses money.** Before commissions the grid made +107.75 USDT, then paid 293.97
USDT in fees. Quiet spells on 1-minute candles are short, so most grids stand down before their take-profits
fill and are closed at market, which is also why few positions count as winners. The daily loss limit keeps the
damage small.

## Robustness: ten stretches of the generator

One 5,000-candle run is one draw. `stretches.json` runs the unchanged configuration over ten consecutive,
non-overlapping 5,000-candle stretches of seed 7's 50,000-candle series, each from the same starting balance:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-50k 50000
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/sireadell-quiet-market-grid/stretches.json
```

The Engine writes `reports/stretches/stretches_USDT.csv` (committed here as `stretches_USDT.csv`) and one
`result.json` per stretch under `reports/stretches/`. Stretch 1 is the submitted run, candle for candle, and
reproduces its figures exactly. The generator draws every candle independently, so the stretches are ten fresh
samples of the same market. They are not ten seeds, because the sample command has no seed option.

| Stretch | Positions closed | Win rate | Before fees | Fees | Net | Max drawdown |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 (submitted) | 95 | 10.5 % | +107.75 | 293.97 | -186.22 | 187.79 |
| 2 | 92 | 7.6 % | +140.59 | 275.46 | -134.86 | 134.86 |
| 3 | 79 | 8.9 % | +209.33 | 405.20 | -195.87 | 198.87 |
| 4 | 74 | 8.1 % | +149.52 | 333.26 | -183.74 | 189.50 |
| 5 | 66 | 16.7 % | +217.25 | 451.23 | -233.97 | 235.92 |
| 6 | 94 | 12.8 % | +319.91 | 612.86 | -292.95 | 314.49 |
| 7 | 66 | 15.2 % | +278.69 | 586.82 | -308.13 | 335.15 |
| 8 | 70 | 5.7 % | +114.78 | 536.64 | -421.87 | 428.73 |
| 9 | 51 | 9.8 % | +296.09 | 688.09 | -392.00 | 396.43 |
| 10 | 59 | 13.6 % | +257.20 | 681.89 | -424.69 | 424.69 |
| **All** | **746** | | **+2,091.11** | **4,865.41** | **-2,774.30** | |

USDT. "Before fees" is `totalPnl + totalCommissions` from each stretch's `result.json`. The other columns are
read directly from it. One continuous 50,000-candle run instead of ten separate ones ends at -2,654.79 USDT
after 4,604.56 USDT of fees (713 positions, all closed).

What this shows, and what it does not:

- **The result is stable.** Every stretch is positive before fees and negative after them. No stretch lost
  more than 425 USDT, and no drawdown reached 430 USDT on a 1,000,000 USDT account. The daily loss limit of 100
  USDT and the market close on standing down keep each loss small.
- **Fees are 2.3 times the gross.** Before fees the stretches made 43 % of what they paid. On this data the grid
  would break even at about 0.043 % per fill, which no Binance spot tier near the base rate offers.
- **The gross is not evidence of a range edge.** The generator is a random walk with an upward drift and no
  ranges, so a long-only grid's gross mostly reflects that drift. Whether ADX-quiet spells on real prices range
  more than they trend is the question this strategy asks, and only real data can answer it.
