# Fast knock

Market: `BTC/USDT`, `ETH/USDT`, `LTC/USDT` and `XRP/USDT` spot on Binance, one cash account, long only, no leverage.
Candles: 15 minutes. C# strategy, loaded with `--plugins`.

A ladder of buy orders under the price has one well-known way to go wrong. In an ordinary dip one or two steps fill and
the price comes back. In a crash every step fills, one after another, and the price keeps falling. The ladder can tell
the two apart, because it knows **how long each step took**. A slow knock at the door is a visitor. A fast one is
trouble. When a step is reached too soon, every order below it is cancelled.

**Result: the entry FAILS. Marks 1, 2, 6 and 7 are met, marks 3, 4 and 5 are not. The idea behind it, that orders under a fast knock are bad ones, is not supported.** Rules, code, settings and marks were published in [commit 57f22f3](https://github.com/Sireadell/bytex/tree/57f22f32e687a3bb9ae6a717a32cd9b5b4f82f3c/examples/community/sireadell-fast-knock) before any market data was read.

## One number, the same for every coin

For a price that wanders without trend and with steady movement there is an exact formula for how soon it reaches a given
distance (the reflection principle, in any textbook on Brownian motion): the chance of falling by `d` within a time is
twice the chance of ending that time more than `d` lower. Put the steps half a normal weekly move apart, ask for the time
that is beaten in 1 case out of 20, and the size of the weekly move cancels out:

> 7 days x 0.5^2 / 3.8415 = **656 minutes, just under 11 hours**

3.8415 is 1.96 squared. The number is the same for BTC in a quiet year and for a small coin in a wild one. Nobody fitted
it, and anyone can check it with a calculator.

It could work because a step reached far too soon says one of two things: the measured movement is out of date, or
somebody has to sell and is not done. Either way the lower orders were priced for a calmer market. It could also be wrong
in an interesting way: the fastest falls might be the ones that bounce best. The test is built to show either.

## Rules

Time comes from the candles' stamps. Fills are only written down when they happen; every decision is taken at a close.

| Part | Rule |
| --- | --- |
| Normal weekly move | root of (168 x the mean squared hourly change) over the last 28 days. At least 640 of the 672 hours must be there, or no ladder is laid |
| Ladder | Monday 00:00 UTC, for each coin that is flat: four equal limit buys at 0.5, 1.0, 1.5 and 2.0 weekly moves under that close, rounded down to the tick, post-only. If the coin is not flat yet, the first close up to 01:00 that finds it flat |
| Pull rule | time from the start to the first step, or from the step above to this one. 656 minutes or less: all unfilled orders of this ladder are cancelled. Two steps in one candle count as fast. A step filled in parts counts at its first part |
| Ladder life | what is unfilled on Friday 00:00 expires. A pulled ladder is not laid again before the next Monday |
| Exit | each lot is sold at the open after 72 hours from its own fill, so everything is out by Monday |
| Stop | one resting sell stop for all lots, 2.5 weekly moves under the start. A candle that closes under it before it could be placed is sold at the next open. Once it is touched, whatever is left is sold too |
| Size | a full ladder that is stopped loses 1 % of equity, and one coin's ladder costs at most 20 % of equity |
| Account brake | equity 10 % under its best, seen on a Monday: no new ladders for 4 weeks, then the best starts again |
| Restart | ladders, lots, times, prices and the brake are saved by `OnSave` and restored by `OnLoad` |

### Controls, in the same code

| `mode` | What it does |
| --- | --- |
| `fastKnock` | the submitted rule |
| `neverPull` | the same ladder, never pulled. Its lots show what the cancelled orders would have earned |
| `pullSlow` | the mirror: pulls when a step was **not** too fast |
| `pullRandom` | pulls by chance at each step, as often as the real rule found a step too fast. 50 seeds |

## Pass marks, written before any run

All four coins, January 2020 to November 2026, 0.1 % per fill, a limit order fills only when the price trades through it.

1. A separate program that sees only the candles and the ladder prices finds the same step times and the same cancelled
   orders as the run, every one.
2. At least 150 ladders with a first fill, and at least 50 ladders in which the rule cancelled something.
3. **The point.** In `neverPull`, the lots the rule would have cancelled earn less on average than the other lots at
   steps 2 to 4.
4. Mark 3 holds in 2020 to 2022 and in 2023 to 2026 separately.
5. Return divided by maximum drawdown is better than that of `neverPull`, and better than at least 45 of the 50
   `pullRandom` runs.
6. Maximum drawdown is smaller than that of `neverPull`.
7. The average trade after fees is above zero.

Every mark must be met for the entry to pass. The chance for `pullRandom` is the share of filled steps that were too fast
in the `fastKnock` run, to three decimals; `tool check` prints it.

What would prove the idea wrong: lots after a fast knock do as well or better (panic is the best time to buy), or
`pullRandom` does as well (buying less was the whole benefit).

## Results

Binance spot, BTC, ETH, LTC and XRP, 15 minute candles, January 2020 to November 2026 (December 2019 warms up), 100,000 USDT.

| Run | Return | Max drawdown | Return / drawdown | Lots | Average lot after fees | Fees USDT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **`fastKnock` (submitted)** | **-1.55 %** | **8.25 %** | **-0.188** | 952 | **+0.363 %** | 4,376 |
| `neverPull` | -4.51 % | 9.87 % | -0.458 | 1,124 | +0.361 % | 4,993 |
| `pullSlow`, the mirror | +8.94 % | 7.19 % | 1.244 | 822 | +1.008 % | 3,899 |
| `pullRandom`, middle of 50 seeds | +0.40 % | 8.30 % | 0.055 | | | |

| Mark | Measured | Passed |
| --- | --- | --- |
| 1. Separate replay | 5,792 step times and 595 cancelled orders, none differ | yes |
| 2. Enough cases | 703 ladders with a first fill, 239 pulls | yes |
| 3. Cancelled lots earn less | cancelled +0.348 %, the others at steps 2 to 4 -0.687 % | **no** |
| 4. In both halves | 2020 to 2022: -1.345 % against -1.623 %. 2023 to 2026: +2.041 % against -0.129 % | **no** |
| 5. Return / drawdown | above `neverPull`, but above only 10 of 50 random runs | **no** |
| 6. Smaller drawdown | 8.25 % against 9.87 % | yes |
| 7. Average trade above zero | +0.363 % | yes |

**What it shows.** The orders the rule would have cancelled did better than the ones it kept, the opposite of the idea.
Pulling still beat never pulling, but pulling the same share of orders by chance did better than that in 40 of 50 runs, so
the gain came from buying less, not from choosing well. A first step was too fast in 10 % of ladders, twice what a steady
trendless price would give.

**The mirror.** `pullSlow` ended with the most money. It is a control, not the entry: it was not the rule that was
promised, and choosing it now would be picking the winner after seeing the results. It would need a test on data that has
not been looked at.

The average lot is above zero while the account lost money: lots differ in size.

`high-first.json` and `low-first.json` gave the same figures and passed the same checks. A separate check rebuilds the
account from the fills and agrees with the Engine at all 245,320 points; 1,840 of 1,840 fills lie inside their candle.
The full output is in `evidence/results/`.

## Weak points

- The four coins fall together. There are far fewer separate events than ladders.
- Several steps can fill inside one candle before any rule can act, and the worst crashes are exactly like that. Those
  lots are counted. The stop is their only protection.
- Buying dips in a long fall loses money. The pull rule limits that and does not cure it.
- All four coins survived to 2026, so the choice of coins is kind to any strategy that buys falls.
- Prices are seen every 15 minutes, so a time can be up to 15 minutes too long.
- While a lot is being sold at an open, the stop covers only the other lots.
- `BTC/USDT` and `ETH/USDT` candles from Binance were used for earlier entries by the same author (#3844 among them).
  This rule was designed without looking at fill times in them, but they are not unseen data.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
dotnet build examples/community/sireadell-fast-knock/strategy -c Release -o ./data/fast-knock/plugins/fast-knock
dotnet test examples/community/sireadell-fast-knock/tests -c Release

# Binance's public archive, each file checked against the SHA-256 published beside it. Once per coin, no account needed
dotnet run --project examples/community/sireadell-fast-knock/tool -c Release -- binance --symbol BTCUSDT --out ./data/fast-knock/binance --catalog ./data/fast-knock/catalog

# the submitted run, then the separate check of it (mark 1)
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/fast-knock/plugins backtest --config examples/community/sireadell-fast-knock/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-fast-knock/tool -c Release -- check --result reports/sireadell-fast-knock/result.json --catalog ./data/fast-knock/catalog
```

The controls are in `evidence/`: `modes.json`, `random.json` (with the printed chance, 0.280, written into `pullChance`),
`high-first.json` and `low-first.json`, which state which end of a candle came first. Every resting order lies under the
price, so that should change nothing; on made-up candles all three runs were the same. They are a check, not evidence.
`tool marks` then judges marks 2 to 7. `tool sample` writes made-up candles, to try all of this without any data.
