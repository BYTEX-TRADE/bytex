# Floorkeeper: keep a coin-backed loan open through a crash

You hold bitcoin and need half of its value in dollars. You can sell half of the coin, or borrow against all of it. If you borrow and the price falls far enough, the lender sells your coin. This strategy opens such a loan and guards it. Every four hours it sizes a short in the perpetual contract, so that if the coin and the contract both fell by half before the next check, the loan would still be open.

![Bitcoin from October 2025 to September 2026. Without the guard the lender sells on 3 February 2026. With the guard the liquidation price moves down with bitcoin and is never reached.](chart.svg)

The blue line is where the lender would sell if only the coin fell. When the contract falls with it, the short gains and the line moves down.

One year of real prices for each loan, after fees, funding and 6% interest. Your own half of the coin is worth 10,000 USDT at the start. The table shows what is left of it and, in brackets, the maximum drawdown:

| Loan opened | Without the guard | With the guard | No loan, half the coin sold |
|---|---|---|---|
| Bitcoin, 1 October 2025 | 2,532 (79%), sold by the lender on 3 February 2026 | 6,213 (61%) | 7,296 (54%) |
| Solana, 1 November 2022 | 2,057 (84%), sold by the lender on 8 November 2022 | 8,190 (89%) | 11,602 (78%) |
| Bitcoin, 1 December 2020 | 47,362 (65%) | 31,654 (70%) | 28,981 (55%) |

The lender sold two of the three loans without the guard and none with it. That does not make a loan better than no loan: selling half of the coin left more in two of the three years, with the smallest drawdown in all of them. The guard also has a price of its own:

- **When the coin rises, the short loses money.** In the last row bitcoin nearly triples, and the short costs most of the difference. The rest is coin that the strategy sold to free margin.
- **When the short costs more than 0.5% a day in funding, the strategy sells coin instead,** and does not buy it back. The Solana loan sold almost half of its coin that way on 9 November 2022. Seven weeks later it was down to 1,296 USDT, less than the 2,057 left without the guard.

Three examples can be picked to look good, so the same Bitcoin loan is also opened in every month from February 2020 to December 2025. The money left is a share of your own 10,000 USDT. One loan in ten ended at or below the worst tenth.

| 71 Bitcoin loans | Sold by the lender | Mean | Median | Worst tenth | Maximum drawdown, median |
|---|---|---|---|---|---|
| Without the guard | 25 | 2.38 | 1.67 | 0.23 | 61.6% |
| With the guard | 0 | 2.27 | 1.43 | 0.47 | 54.5% |
| No loan, half the coin sold | 0 | 1.82 | 1.48 | 0.54 | 47.6% |

Of the 25 loans that the lender sold, the guard left more money in 24. Of the other 46 it left more in 6. Selling half of the coin left more than the guarded loan in 37 of the 71, and in 23 of those 25.

The settings were chosen on these same prices, so this is not a test on unseen ones: [STUDY.md](STUDY.md#how-the-settings-were-chosen) says how. Set for a fall of 40% or 60% instead of 50%, the guard also keeps all 71 from being sold.

**This entry is meant for bitcoin.** On smaller coins the guard breaks. Of 687 loans on ten coins, 386 were liquidated without the guard and 81 with it, and 75 ended below zero with it instead of 35: the coin no longer covered the loan. 71 of the 81 went in one hour on 10 October 2025, when six coins fell by 53% to 68% between two checks. [STUDY.md](STUDY.md) covers all ten coins, where the guard fails, and what other settings do.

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

At the start the hedge is 0.60 floors: a short of 0.066 BTC against 0.175 BTC of coin. If both markets then fell by 50%, the coin and the gain on the short would together be worth 1.10 floors. With a cushion of 2.20 or more the formula asks for no short.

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

Coin is sold only when that is more than 1% of the floor. The settings are in the `payload` of `backtest.json`, the interest in the `amount` of its venue module.

## Assumptions and limits

- **The lender is the Engine's margin account.** It liquidates the coin when the coin is worth less than 1.25 times what is owed: `marginMaint` 0.20 in `instruments.csv`. A real lender sets its own limit. The same account holds the short, so a gain on it counts at once. With a separate lender you would have to move that money before the next check.
- **Leverage is 10** (`defaultLeverage`): every position ties up a tenth of its value as margin. That decides when the margin rule above sells coin. It does not size the short, which is never larger than the coin. At a leverage of 5 none of the 71 Bitcoin loans is liquidated either.
- **Costs.** Interest is 50 USDT on the first of every month while the loan is open: 6% a year of the 10,000 USDT borrowed at the start, also after a part has been repaid. The venue module `floorkeeper.monthlyCharge` in this folder takes it. Fees are 0.1% for the coin and 0.05% for the perpetual contract, and every order is a market order.
- **Fills follow the path of every hourly candle** (`barExecution: ohlcPath`). A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high. An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`).
- **A fall of more than half between two checks can end the loan, and so can a spike in the coin alone.** With a cushion of 1.60 the coin may fall by about 37% before the contract has followed. Ten of the 687 guarded loans ended in such an hour, two of them on ether in March 2020.

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine, the tool, and the figures in the tables of both pages.
