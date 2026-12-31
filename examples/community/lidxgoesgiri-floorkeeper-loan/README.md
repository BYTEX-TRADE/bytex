# Floorkeeper: keep a coin-backed loan open through a crash

You hold bitcoin and need dollars. You expect it to rise, so you do not want to sell, and borrow half of its value against it. If the price falls far enough instead, the lender sells your coin. This strategy guards such a loan. Every four hours it sizes a short in the perpetual contract, a futures position that gains when the price falls. The short is large enough that the loan would still be open if the coin and the contract both halved before the next check.

The loan was opened in every month from February 2020 to December 2025, with the Engine's simulated margin account as the lender. The table shows what was left after a year, at the median, as a multiple of your own money:

| 71 Bitcoin loans | Without the guard | With the guard | No loan, half the coin sold |
|---|---|---|---|
| Sold by the lender | 25 | 0 | 0 |
| Bitcoin rose by half or more (35 loans) | 3.35 | 2.81 | 2.33 |
| It rose by less (7 loans) | 1.52 | 1.25 | 1.29 |
| It fell (29 loans) | 0.25 | 0.61 | 0.70 |

**Why not sell half of the coin instead?** If you do not expect a rise by half or more within the year, do that: it left more in all 36 loans without one. With such a rise the guarded loan left more in 34 of 35. By these medians it keeps about half of what borrowing brings then, and takes away about four fifths of what borrowing costs when bitcoin falls.

**On years that the settings had not seen,** 2017 to 2019, the lender sold 13 of 17 loans without the guard, and none with it. In only 4 of those years did bitcoin rise by half or more, and selling half left more in 16 of the 17. The rules of [that test](STUDY.md#a-test-on-2017-to-2019) were published before its prices were downloaded. The strategy has changed once since then, [because the Engine did](STUDY.md#the-engine-changed-after-the-test).

![Bitcoin from October 2025 to September 2026. Without the guard the lender sells on 3 February 2026. With the guard the liquidation price moves down with bitcoin and is never reached.](chart.svg)

This is the run submitted here. The blue line is where the lender would sell if only the coin fell. When the contract falls with it, the short gains and the line moves down. The picture is drawn from the prices of that year, `result.json` and `compare/btc-no-guard/result.json`.

## The strategy

**The idea** is portfolio insurance: in 1987 Black and Jones described how to hold a multiple of the cushion above a floor, so that the floor survives a fall of a given size. Here the floor is the liquidation price of a loan, and a short in the perpetual contract takes the place of selling.

**Market and candles.** The spot market and the perpetual contract of one coin at Binance, in candles of one hour, with the funding rates.

**Entry and exit.** In the first hour it buys coin for twice its money, so half of the coin is borrowed. It never buys coin again. The backtest closes everything after a year.

**Position size.** One hour after the purchase, and then at 00:00, 04:00 and every four hours (UTC), it sizes the short from the last close:

```
owed    = value of the coin - equity
floor   = owed / 0.80                 the value of the coin at which the Engine liquidates it
cushion = value of the coin / floor   1.60 when the loan is opened
hedge   = (1.10 - cushion x (1 - 0.50)) / 0.50, not below 0 and not above 1.10
short   = hedge x floor, never more than the coin
```

At the start the hedge is 0.60 floors: a short of 0.066 BTC against 0.175 BTC of coin. If both markets then fell by 50%, the coin and the gain on the short would together be worth 1.10 floors.

**Risk rules,** each with an order that shows it:

| Rule | Example (UTC) | File | Field |
|---|---|---|---|
| Open the short | 2025-10-01 02:00 | `result.json` | `orders[1]` |
| The coin fell and the short is more than 1% of the floor too small: enlarge it | 2025-10-11 08:00 | `result.json` | `orders[2]` |
| The coin rose and the short is more than 9% of the floor too large: cut it | 2022-11-22 16:00 | `compare/sol-2022/result.json` | `orders[20]` |
| The short paid more than 0.5% funding in 24 hours: close it, and sell coin to repay part of the loan | 2022-11-09 04:00 | `compare/sol-2022/result.json` | `orders[6]` |
| Free margin is less than twice what a larger short needs: sell coin | 2021-01-11 04:00 | `compare/btc-2020/result.json` | `orders[24]` |
| Without the guard: the Engine liquidates the coin | 2026-02-03 20:00 | `compare/btc-no-guard/result.json` | `orders[1]` |

One more rule has no order here: with a cushion below 1.10 no short is large enough, so the strategy closes it and sells coin. It [comes up in one loan](STUDY.md#how-the-settings-were-chosen) of all the tables, because the rule on margin sells coin before that.

The rule is in `Floorkeeper.Strategies/Loan/LoanPlan.cs`, and `LoanGuard.cs` next to it carries it out. The settings are in the `payload` of `backtest.json`.

## Results

One year of real prices for each loan, after fees, funding and 6% interest. A loan starts with 10,000 USDT of your own and 10,000 USDT borrowed, all in the coin; the last column starts with your own 10,000 USDT only. The table shows what is left of your own money and, in brackets, the maximum drawdown:

| Loan opened | Without the guard | With the guard | No loan, half the coin sold |
|---|---|---|---|
| Bitcoin, 1 October 2025 | 2,532 (79%), sold by the lender on 3 February 2026 | 6,263 (61%) | 7,296 (54%) |
| Bitcoin, 1 December 2020 | 47,362 (65%) | 31,885 (71%) | 28,981 (55%) |

The first row is the submitted run. The second shows what the guard costs: bitcoin nearly triples, and the short loses most of the difference.

These are the 71 loans again, next to *a guard that sells coin*, which is this strategy told never to go short. They overlap, so one crash counts in up to twelve of them.

| 71 Bitcoin loans | Without the guard | With the guard | A guard that sells coin | No loan, half the coin sold |
|---|---|---|---|---|
| Sold by the lender | 25 | 0 | 0 | 0 |
| Median when bitcoin rose by half or more (35 loans) | 3.35 | 2.81 | 3.02 | 2.33 |
| Median when it rose by less (7 loans) | 1.52 | 1.25 | 1.29 | 1.29 |
| Median when it fell (29 loans) | 0.25 | 0.61 | 0.49 | 0.70 |
| Median of all 71 | 1.67 | 1.37 | 1.51 | 1.48 |
| Average of all 71 | 2.38 | 2.29 | 2.11 | 1.82 |
| The worst loan left | 0.02 | 0.23 | 0.11 | 0.30 |
| Maximum drawdown, median (deepest) | 61.6% (98.1%) | 54.5% (79.9%) | 58.0% (90.5%) | 47.6% (74.4%) |

- **Why a short, when selling coin to repay the loan keeps it open too?** The short left more in all 29 loans in which bitcoin fell, and in 43 of all 71. In the test it did so in 6 of 7, and in 11 of all 17.
- **The short needs margin.** In 40 of the 71 loans the guard sold some of the coin as well, to free margin; in the loan of December 2020 it was a quarter.
- **The settings were [chosen on these same prices](STUDY.md#how-the-settings-were-chosen).** Only the test is on prices that they had not seen. The archive has no contract prices from 2017 to 2019, so there the contract trades at the prices of the coin.
- **This entry is meant for bitcoin.** Of 687 loans on [ten coins](STUDY.md#where-it-fails), 386 were liquidated without the guard and 76 with it, and 74 ended below zero with it instead of 35: the coin no longer covered the loan. 71 of the 76 went in one hour on 10 October 2025, when six coins fell by 53% to 68% between two checks. A guard that sells coin does better there: 19 were liquidated with it, and 9 ended below zero. In bitcoin neither lost a loan, and the worst one left 0.23 with the short, against 0.11.

## Run it

You need the .NET 10 SDK and a connection to `data.binance.vision`, Binance's public archive. It needs no account, no key and no seed. The results are from release 1.0.3 of the Engine, commit `861579d`. From the root of the repository:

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

The last command prints `match`, or names the first thing that differs. All four take about 50 seconds on a Windows desktop that already has the NuGet packages. [STUDY.md](STUDY.md#the-other-runs) has the commands for the other runs and tables.

This works out all six runs of this folder [a second time](STUDY.md#a-second-calculation), without the Engine and without .NET:

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-loan/check.py
```

## What to check

| What | Value | File | Field |
|---|---|---|---|
| Your own money at the start | 10,000 USDT | `result.json` | `currencies[0].startingBalance` |
| Money left after a year, everything closed | 6,263.35 USDT | `result.json` | `currencies[0].endingBalance` |
| Maximum drawdown | 60.91% | `result.json` | `currencies[0].maxDrawdownPercent` |
| Orders | 19 | `result.json` | `totalOrders` |
| Trading fees | 43.86 USDT | `result.json` | `currencies[0].totalCommissions` |
| Liquidations | 0 | `result.json` | `liquidations` |
| The same loan without the guard | 2,531.89 USDT | `compare/btc-no-guard/result.json` | `currencies[0].endingBalance` |
| No loan, half the coin sold | 7,295.50 USDT | `tables/no-loan.csv` | `BTC 2025-10 none ending_balance` |

## Assumptions and limits

- **It has run only in backtests.** The Engine's exchange adapters trade spot from a cash account, which cannot borrow, so it cannot run on a live venue yet.
- **The lender** liquidates the coin when it is worth less than 1.25 times what is owed (`marginMaint` 0.20 in `instruments.csv`). A real lender sets its own limit. The same account holds the short, so a gain on it counts at once. With a separate lender you would have to move that money first.
- **Margin.** The coin ties up a fifth of its value, the short a tenth. A loss on paper is taken off what is free, and a profit on paper does not count.
- **A fall of more than half between two checks can end the loan, and so can a smaller spike.** Falls ended 71 of the 687 guarded loans, spikes 5: the Engine takes one market through its hour before the other, so the coin can be down while the contract is not.
- **Costs.** Interest is 50 USDT on the first of every month, 6% a year of what was borrowed at the start, and a venue module in this folder takes it. Fees are 0.1% for the coin and 0.05% for the contract, and every order is a market order.
- **Fills.** A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high (`barExecution: ohlcPath`). An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`).

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine, the tool, and the figures in the tables of both pages.
