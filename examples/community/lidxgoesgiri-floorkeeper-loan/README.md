# Floorkeeper: keep a coin-backed loan open through a crash

You hold bitcoin and need half of its value in dollars. You can sell half of the coin, or borrow against all of it. If you borrow and the price falls far enough, the lender sells your coin. This strategy opens such a loan, with the Engine's simulated margin account as the lender, and guards it. Every four hours it sizes a short in the perpetual contract, a futures position that gains when the price falls. The short is large enough that the loan would still be open if the coin and the contract both halved before the next check.

**The lender sold none of the guarded Bitcoin loans.** Without the guard it sold 25 of the 71 opened from 2020 to 2025, and 13 of the 17 in [a test on 2017 to 2019](STUDY.md#a-test-on-2017-to-2019). The rules of that test were published before its prices were downloaded.

**Who it is for:** somebody who borrows because they expect the coin to rise by half or more in a year, and wants to lose less if it falls instead. Without such a rise, selling half of the coin left more than this strategy in every Bitcoin loan below, and in the test it did so in all 17. In many countries selling coin is taxed and borrowing against it is not; no tax is counted here.

![Bitcoin from October 2025 to September 2026. Without the guard the lender sells on 3 February 2026. With the guard the liquidation price moves down with bitcoin and is never reached.](chart.svg)

The blue line is where the lender would sell if only the coin fell. When the contract falls with it, the short gains and the line moves down. The picture is drawn from the two runs in the first row of the table.

One year of real prices for each loan, after fees, funding and 6% interest. Each loan starts with 10,000 USDT of your own and 10,000 USDT borrowed, all of it in the coin; the last column starts with your own 10,000 USDT only. The table shows what is left of your own money and, in brackets, the maximum drawdown, which is the deepest fall from a peak:

| Loan opened | Without the guard | With the guard | No loan, half the coin sold |
|---|---|---|---|
| Bitcoin, 1 October 2025 | 2,532 (79%), sold by the lender on 3 February 2026 | 6,213 (61%) | 7,296 (54%) |
| Solana, 1 November 2022 | 2,057 (84%), sold by the lender on 8 November 2022 | 8,190 (89%) | 11,602 (78%) |
| Bitcoin, 1 December 2020 | 47,362 (65%) | 31,654 (70%) | 28,981 (55%) |

Selling half of the coin left more in two of the three years, with the smallest drawdown in all of them. The guard has a price of its own:

- **When the coin rises, the short loses money.** In the last row bitcoin nearly triples, and the short costs most of the difference. The rest is coin that the strategy sold to free margin.
- **When the short costs more than 0.5% a day in funding, the strategy sells coin instead,** and does not buy it back. The Solana loan sold almost half of its coin that way on 9 November 2022, and its drawdown became deeper than without the guard.

Three examples can be picked to look good, so the same Bitcoin loan is also opened in every month from February 2020 to December 2025. The loans overlap: one crash counts in up to twelve of them. The table shows what was left after a year, as a multiple of your own money. *A guard that sells coin* is this strategy told never to go short (`maxFundingPerDay: 0`): it repays a part of the loan instead.

| 71 Bitcoin loans | Without the guard | With the guard | A guard that sells coin | No loan, half the coin sold |
|---|---|---|---|---|
| Sold by the lender | 25 | 0 | 0 | 0 |
| Median when bitcoin rose by half or more (35 loans) | 3.35 | 2.73 | 3.02 | 2.33 |
| Median when it rose by less (7 loans) | 1.52 | 1.25 | 1.29 | 1.29 |
| Median when it fell (29 loans) | 0.25 | 0.61 | 0.49 | 0.70 |
| Median of all 71 | 1.67 | 1.43 | 1.51 | 1.48 |
| Mean | 2.38 | 2.27 | 2.11 | 1.82 |
| The worst tenth left at most | 0.23 | 0.47 | 0.33 | 0.54 |
| The worst loan left | 0.02 | 0.24 | 0.11 | 0.30 |
| Maximum drawdown, median (deepest) | 61.6% (98.1%) | 54.5% (79.8%) | 58.0% (90.5%) | 47.6% (74.4%) |

When bitcoin rose by half or more, the guarded loan left more than selling half of the coin in 34 of 35 loans, and less than the loan without the guard in 33. When it fell, it left more than the loan without the guard in 28 of 29. Selling half left more than the guarded loan in all 36 loans without such a rise, and had the smaller drawdown in all 71.

**Why a short, when selling coin keeps the loan open too?** In the 29 loans in which bitcoin fell, the short left more every time and no coin was sold. In the other 42 it left more in 14. Repaying a dollar lowers the liquidation price at once, so a guard that sells coin needs the smaller trade. It keeps more of the risk, which helps in a rise and hurts in a fall.

The settings were [chosen on these same prices](STUDY.md#how-the-settings-were-chosen). So the strategy also ran once on the years before, by rules that were published first. Binance's archive has no contract prices from those years, so there the contract trades at the prices of the coin.

| 17 Bitcoin loans of the test | Without the guard | With the guard | A guard that sells coin | No loan, half the coin sold |
|---|---|---|---|---|
| Sold by the lender | 13 | 0 | 0 | 0 |
| Median when bitcoin rose by half or more (4 loans) | 2.32 | 1.46 | 1.90 | 1.77 |
| Median when it rose by less (6 loans) | 0.23 | 0.99 | 1.05 | 1.33 |
| Median when it fell (7 loans) | 0.24 | 0.35 | 0.21 | 0.40 |
| Median of all 17 | 0.24 | 0.82 | 0.97 | 1.24 |
| The worst loan left | 0.18 | 0.22 | 0.09 | 0.26 |
| Maximum drawdown, median (deepest) | 79.8% (92.3%) | 72.3% (87.0%) | 78.8% (94.5%) | 68.5% (81.9%) |

All guarded loans stayed open, as the rules of the test expected. The rest was not as good. When bitcoin fell, the guard left more than no guard in only 5 of 7 loans. Selling half of the coin left more than the guarded loan in all 17.

**This entry is meant for bitcoin.** On other coins the guard can break. Of 687 loans on [ten coins](STUDY.md), 386 were liquidated without the guard and 81 with it, and 75 ended below zero with it instead of 35: the coin no longer covered the loan. The worst, on Ethereum, left a debt of 8,498 USDT. 71 of the 81 went in one hour on 10 October 2025, when six coins fell by 53% to 68% between two checks. A guard that sells coin does better there: 19 of the 687 were liquidated with it, and 9 ended below zero. In the test the lender sold 3 of 61 guarded loans in 5 other coins, and 51 without the guard.

## Run it

You need the .NET 10 SDK and a connection to `data.binance.vision`, Binance's public archive. There is no account, no key and no seed. From the root of the repository:

```sh
# 1. Prices: 36 files, 1 MB. Each must match its SHA-256 in checksums.csv.
dotnet run --project examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tool -- data --config examples/community/lidxgoesgiri-floorkeeper-loan/backtest.json
# 2. The strategy
dotnet build examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Strategies -c Release -o ./plugins/floorkeeper-loan
# 3. The backtest
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-loan backtest --config examples/community/lidxgoesgiri-floorkeeper-loan/backtest.json --output ./reports
# 4. Is it the submitted result?
dotnet run --project examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tool -- verify --expected examples/community/lidxgoesgiri-floorkeeper-loan/result.json --actual ./reports/floorkeeper-loan-btc/result.json
```

The last command prints `match`, or names the first order, fill, payment or balance that differs. All four take about 50 seconds on a Windows desktop that already has the NuGet packages.

If the Engine has changed since release 1.0.1, `git restore --source 0cc833dadc17d5e616a2109f1c7f184541184ab8 -- src` brings back the version of these results.

## What to check

| What | Value | File | Field |
|---|---|---|---|
| Your own money at the start | 10,000 USDT | `result.json` | `currencies[0].startingBalance` |
| Money left after a year, everything closed | 6,213.34 USDT | `result.json` | `currencies[0].endingBalance` |
| Maximum drawdown | 60.93% | `result.json` | `currencies[0].maxDrawdownPercent` |
| Orders | 20 | `result.json` | `totalOrders` |
| Trading fees | 44.00 USDT | `result.json` | `currencies[0].totalCommissions` |
| Interest payments of 50 USDT | 12 | `result.json` | `moduleCharges` |
| Liquidations | 0 | `result.json` | `liquidations` |
| The same loan without the guard | 2,531.89 USDT | `compare/btc-no-guard/result.json` | `currencies[0].endingBalance` |
| Its liquidations | 1 | `compare/btc-no-guard/result.json` | `liquidations` |
| No loan, half the coin sold | 7,295.50 USDT | `tables/no-loan.csv` | `BTC 2025-10 none ending_balance` |

The other runs, with their commands and figures, are in [STUDY.md](STUDY.md#the-other-runs).

## A second calculation

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-loan/check.py
```

This works out the six runs of this page again, without the Engine and without .NET, and compares every order, payment, hourly balance and total with the `result.json` files. It is one file of plain Python, 3.9 or later. The account, the fills and the rule are written out in it a second time, and it shares no code with the Engine or the strategy. With `--tables` it does the same for all 6956 rows of the 14 tables, from 63 MB of prices, in about three minutes. It has the same author, so it can find a slip in the code or in a table, but not a mistake in the idea.

## The strategy

**The idea** is portfolio insurance: in 1987 Black and Jones described how to hold a multiple of the cushion above a floor, so that the floor survives a fall of a given size. Here the floor is the liquidation price of a loan, and a short in the perpetual contract takes the place of selling.

**Market and candles.** The spot market and the perpetual contract of one coin at Binance, in candles of one hour, with the funding rates.

**Entry and exit.** In the first hour it buys coin for twice its money, so half of the coin is borrowed. It never buys coin again. After a restart it knows about the loan from what it saved through the Engine, or else from the coin that the Engine still reports as its position; with neither it opens a new one. The backtest closes everything after a year.

**Position size.** One hour after the purchase, and then at 00:00, 04:00 and every four hours (UTC), it sizes the short from the last close:

```
owed    = value of the coin - equity
floor   = owed / 0.80                 the value of the coin at which the Engine liquidates it
cushion = value of the coin / floor   1.60 when the loan is opened
hedge   = (1.10 - cushion x (1 - 0.50)) / 0.50, not below 0 and not above 1.10
short   = hedge x floor, never more than the coin
```

At the start the hedge is 0.60 floors: a short of 0.066 BTC against 0.175 BTC of coin. If both markets then fell by 50%, the coin and the gain on the short would together be worth 1.10 floors. With a cushion of 2.20 or more the formula asks for no short. With less than 1.10 even a short on all of the coin would not be enough, and the strategy sells coin instead.

**Risk rules,** each with an order that shows it:

| Rule | Example (UTC) | File | Field |
|---|---|---|---|
| Buy the coin | 2025-10-01 01:00 | `result.json` | `orders[0]` |
| Open the short | 2025-10-01 02:00 | `result.json` | `orders[1]` |
| The coin fell and the short is more than 1% of the floor too small: enlarge it | 2025-10-11 08:00 | `result.json` | `orders[2]` |
| The coin rose and the short is more than 9% of the floor too large: cut it | 2022-11-22 16:00 | `compare/sol-2022/result.json` | `orders[20]` |
| The short paid more than 0.5% funding in 24 hours: close it | 2022-11-09 04:00 | `compare/sol-2022/result.json` | `orders[6]` |
| and sell coin to repay part of the loan instead | 2022-11-09 04:00 | `compare/sol-2022/result.json` | `orders[7]` |
| Free margin is less than twice what a larger short needs: sell coin | 2021-02-10 16:00 | `compare/btc-2020/result.json` | `orders[57]` |
| Without the guard: the Engine liquidates the coin | 2026-02-03 20:00 | `compare/btc-no-guard/result.json` | `orders[1]` |

Coin is sold only when that is more than 1% of the floor. One more rule has no order here, because none of these runs needed it: with a cushion below 1.10 the strategy closes the short and sells coin. In the test it kept [8 loans in other coins](STUDY.md#the-result) open. The settings are in the `payload` of `backtest.json`, the interest in the `amount` of its venue module.

## Assumptions and limits

- **It has run only in backtests.** The Engine's exchange adapters trade spot from a cash account, which cannot borrow, so it cannot run on a live venue yet.
- **The lender** liquidates the coin when the coin is worth less than 1.25 times what is owed: `marginMaint` 0.20 in `instruments.csv`. A real lender sets its own limit. The same account holds the short, so a gain on it counts at once. With a separate lender you would have to move that money before the next check.
- **Leverage is 10** (`defaultLeverage`): every position ties up a tenth of its value as margin. That decides when the margin rule above sells coin, not the size of the short.
- **Costs.** Interest is 50 USDT on the first of every month while the loan is open: 6% a year of the 10,000 USDT borrowed at the start, also after a part has been repaid. The venue module `floorkeeper.monthlyCharge` in this folder takes it. Fees are 0.1% for the coin and 0.05% for the perpetual contract, and every order is a market order.
- **Fills follow the path of every hourly candle** (`barExecution: ohlcPath`). A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high. An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`).
- **A fall of more than half between two checks can end the loan, and so can a smaller spike.** Falls ended 71 of the 687 guarded loans, spikes 10: the Engine takes one market through its hour before the other, so the coin can be down while the contract is not. How far the coin alone may fall is 1 - 1/cushion. In the main run that went from 37% at the opening to 28% on 1 September 2026.

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine (also stopped and loaded again after every hour of a run), the tool, and the figures in the tables of both pages.
