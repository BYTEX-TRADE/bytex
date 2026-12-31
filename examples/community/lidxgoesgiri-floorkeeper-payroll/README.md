# Floorkeeper: keep a crypto treasury able to pay its wages

Your team keeps its money in ether and pays wages in dollars on the first of every month. If ether falls far enough, the money is gone before the year is over. This strategy, the guard, checks the treasury once a day. It holds just enough dollars that ether could fall by half before the next check and every wage still to come could be paid. When ether rises again, it buys some back.

**It was tested twice on prices that its settings had not seen,** by rules that were published before those prices were downloaded:

| Treasuries that missed a wage | No guard | Sold once | Guard | Dollars on day one |
|---|---|---|---|---|
| 1344 in 20 other coins, opened 2020 to 2025 | 555 | 304 | 2 | 2 |
| 183 in 21 coins, opened 2017 to 2019 | 120 | 63 | 0 | 0 |

**Why check every day?** *Sold once* is the guard with its first sale only: after that it sells coin just for the next wage. One sale covers one fall by half, but not the next. Where the coin lost more than half within the year, 291 of the 370 treasuries that sold once missed a wage, and none with the guard. This column was worked out after both tests, to show what the daily check is for.

**Why not put all the wages in dollars on day one?** That is at least as safe: the 2 that missed a wage were short by less than a cent, with coin still in the treasury. In the first test it also left more than the guard in all 776 treasuries whose coin fell. But it sells about 80% of the coin at once and buys next to none back. The guard sells about 63% at first, and buys some back when the coin rises. So where the coin rose by half or more, the guard left more in 267 of 361. The guard is for a team that sees more than about one chance in four of such a rise within the year, and must not miss a wage if it does not come.

![150,000 USDT in ether from October 2025 to September 2026 at every midnight UTC, and the wages still to pay. Without the guard it is worth less than those wages for the first time on 14 November 2025, and empty on 1 July 2026. With the guard it covers them on every day. With all wages in dollars on day one it covers them too, and ends a little higher.](chart.svg)

The picture is the run submitted here: 150,000 USDT in ether from October 2025, and twelve wages of 10,000 USDT. Ether lost 35% in that year. Without the guard the treasury paid 8 of 12 wages in full, with it 12 of 12. The Engine counts the wages as a loss, so its report says -91%. Without them the treasury lost 11%, with a maximum drawdown of 21%.

When ether rises, the order turns round. Opened in October 2023, before ether rose by 54%, the same treasury ended with 116,076 USDT without the guard, 69,737 with it and 45,786 with dollars on day one. Both pictures are drawn from `result.json` and the five results in `compare/`.

![The same treasury from October 2023 to September 2024. All three plans pay every wage, and the guard ends between the other two.](chart-2023.svg)

## The strategy

**Idea.** Portfolio insurance, as Black and Jones described it in 1987: hold a multiple of the money above a floor in the risky asset, so that the floor survives a fall of a given size. Here the floor is not a share of the money but the wages still to pay. It gets lower with every payday, and what counts is whether each wage is paid.

**Market and candles.** The spot market of one coin at Binance, candles of one hour, a cash account without margin.

**Entry and exit.** In the first hour of the backtest it buys coin with 99% of the money, which stands for a treasury that is in the coin already. After the twelfth payday the strategy does nothing more, and the backtest sells what is left.

**Position size.** In the hour after that purchase, and then in the first hour of every day (UTC), it sizes its cash from the last close:

```
cushion = (coin x close x 0.998 + cash) / wages left          1.25 when the treasury is opened
needed  = (1.02 - cushion x (1 - 0.50)) / 0.50 x wages left   not below 0 and not above 1.02 x wages left,
                                                              in the two days before a payday at least 1.02 wages
```

If the coin then falls by 50%, the coin and the cash are together worth 1.02 times the wages left. The 0.998 sets 0.2% aside for the fee and a worse price.

**Risk rules,** each with an order that shows it:

| Rule | Example (UTC) | File | Field |
|---|---|---|---|
| Sell what the first check finds too much | 2025-10-01 02:00 | `result.json` | `orders[1]` |
| The cash is short by more than 1% of the wages left: sell coin | 2025-10-11 00:00 | `result.json` | `orders[2]` |
| A payday is within two days: close a smaller gap as well, and buy nothing | 2025-10-31 00:00 | `result.json` | `orders[3]` |
| There is more cash than needed, by over 10% of the wages left: buy coin back | 2026-08-20 00:00 | `result.json` | `orders[14]` |
| No guard: sell coin for the next wage only, two days before it is due | 2025-10-30 00:00 | `compare/eth-no-guard/result.json` | `orders[1]` |

The rule is in `Floorkeeper.Strategies/Payroll/PayrollPlan.cs`, and `PayrollGuard.cs` next to it carries it out. The settings are in the `payload` of `backtest.json`. The wages stand in two places there: the strategy saves up for `wage`, and the venue module takes `amount`. Sold once is the guard with `rebalance: false`. Dollars on day one is the guard set for a fall of 100%, without its margin of 2%.

## Results

This is the first of the two tests, [on 20 other coins](STUDY.md#a-test-on-20-other-coins): a treasury opened in every month from February 2020 to December 2025, on Binance prices and after fees. What was left is a share of the 150,000 USDT. Below zero is what was missing.

| 1344 treasuries in 20 other coins | No guard | Sold once | Guard | Dollars on day one |
|---|---|---|---|---|
| Missed a wage | 555 | 304 | 2 | 2 |
| Median when the coin rose by half or more (361) | 1.47 | 0.90 | 0.76 | 0.59 |
| Median when it rose by less (207) | 0.31 | 0.27 | 0.19 | 0.24 |
| Median when it fell (776) | -0.10 | 0.02 | 0.03 | 0.10 |
| Median drawdown, wages not counted as a loss | 56% | 33% | 29% | 20% |
| Deepest drawdown, wages not counted as a loss | 90% | 88% | 90% | 84% |

STUDY.md has the same table for [71 treasuries in ether](STUDY.md#71-treasuries-in-ether), on which the settings were chosen: 20 missed a wage without the guard, and none with it.

- **The guard saved all 555 that missed a wage without it, and made 2 others miss one.** Both held FET, which lost 62% between two checks in March 2020. The guard then sold all the coin that was left. Without it both would have paid all twelve wages, because FET rose again. With a check every hour (`checkEveryHours: 1`) all 1344 paid every wage, and the median was 0.07 instead of 0.08. That was tried after the test, so the submitted setting is still one check a day. In the second test the hourly check was no better.
- **The daily check costs money when the coin rises,** because it sells after a fall and buys back after a rise. With a rise by half or more the treasury that sold once had 0.90 left at the median, and the guard 0.76.
- **When the guard pays off.** With a rise by half or more it left 0.17 of the starting money more than dollars on day one, at the median, and without one 0.06 less. So such a rise [needs a chance of about one in four](STUDY.md#how-likely-a-rise-must-be), and of one in three by the second test. It came in 27% of the 1344 treasuries, and in only 9% of the 183 in [the second test](STUDY.md#the-result-of-this-test), where the coin fell in 145.

## Run it

You need the .NET 10 SDK and a connection to `data.binance.vision`, Binance's public archive. There is no account, no key and no seed. The results are from release 1.0.3 of the Engine, commit `861579d`. From the root of the repository:

```sh
# 1. Prices: 12 files, 0.5 MB. Each must match its SHA-256 in checksums.csv.
dotnet run --project examples/community/lidxgoesgiri-floorkeeper-payroll/Floorkeeper.Tool -- data --config examples/community/lidxgoesgiri-floorkeeper-payroll/backtest.json
# 2. The strategy
dotnet build examples/community/lidxgoesgiri-floorkeeper-payroll/Floorkeeper.Strategies -c Release -o ./plugins/floorkeeper-payroll
# 3. The backtest
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-payroll backtest --config examples/community/lidxgoesgiri-floorkeeper-payroll/backtest.json --output ./reports
# 4. Is it the submitted result?
dotnet run --project examples/community/lidxgoesgiri-floorkeeper-payroll/Floorkeeper.Tool -- verify --expected examples/community/lidxgoesgiri-floorkeeper-payroll/result.json --actual ./reports/floorkeeper-payroll-eth/result.json
```

The last command prints `match`, or names the first difference. All four take about 70 seconds on a Windows desktop that already has the NuGet packages. [STUDY.md](STUDY.md) has the commands for the other runs and tables.

## What to check

| What | Value | File | Field |
|---|---|---|---|
| Money at the start | 150,000 USDT | `result.json` | `currencies[0].startingBalance` |
| What a payday takes | -10,000 USDT | `result.json` | `moduleCharges[0].amount` |
| Money left after the last wage, everything sold | 13,242.15 USDT | `result.json` | `currencies[0].endingBalance` |
| Maximum drawdown, the twelve wages counted as a loss | 91.61% | `result.json` | `currencies[0].maxDrawdownPercent` |
| The same, wages not counted as a loss | 20.81% | `tables/payrolls-125.csv` | `ETH 2025-10 guard drawdown_without_charges_percent` |
| Orders | 20 | `result.json` | `totalOrders` |
| Trading fees | 295.65 USDT | `result.json` | `currencies[0].totalCommissions` |
| No guard: money left | -33,737.45 USDT | `compare/eth-no-guard/result.json` | `currencies[0].endingBalance` |
| Sold once: money left | 6,879.16 USDT | `tables/eth-sold-once.csv` | `ETH 2025-10 guard ending_balance` |
| Dollars on day one: money left | 19,326.27 USDT | `compare/eth-wages-in-dollars/result.json` | `currencies[0].endingBalance` |

## A second calculation

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-payroll/check.py
```

This works out all six runs of this folder again, without the Engine and without .NET, and compares every order, wage, hourly balance and total with the `result.json` files. It is one file of plain Python, 3.9 or later. The account, the fills and the rule are written out in it a second time, and it shares no code with the Engine or the strategy. With `--tables` it does the same for all 20292 rows of the 19 tables, from 94 MB of prices, in about three minutes. It has the same author, so it can find a slip in the code or in a table, but not a mistake in the idea.

## Assumptions and limits

- **It has never traded real money.** It has run in backtests, and for a few minutes [on live prices](LIVE.md) with simulated fills. [Before a real account](LIVE.md#before-a-real-account) there is more to do.
- **A fall of more than half between two checks can cost wages.** The ten coins that the settings were chosen on fell by 48% at most, and all 695 treasuries paid every wage. Some had little to spare: one in SOL ended with 304 USDT.
- **It protects only while it runs,** and [leaves no order at the venue](STUDY.md#how-the-settings-were-chosen).
- **Wages are due at 00:00 UTC on the first of the month.** In the backtest a venue module in this folder takes them. On a live venue you have to take each wage out yourself.
- **Dollars earn nothing** while they wait for a payday, and 1 USDT counts as one dollar.
- **Fees are 0.1%** and every order is a market order. A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high (`barExecution: ohlcPath`). An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`). At the end of 583 of the 1344 guarded treasuries that was too little to sell all the coin, and the rest counts at the last price.

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-payroll/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine, the tool, and the figures in the tables of both pages.
