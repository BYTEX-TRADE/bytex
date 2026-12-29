# Floorkeeper: keep a crypto treasury able to pay its wages

Your team keeps its money in ether and pays wages in dollars on the first of every month. If ether falls far enough, the money is gone before the year is over. This strategy, the guard, checks the treasury once a day. It holds just enough dollars that ether could fall by half before the next check and every wage still to come could be paid. When ether rises again, it buys some back.

**It was tested twice on prices that its settings had not seen,** by rules that were published before those prices were downloaded. On 20 other coins 555 of 1344 treasuries missed a wage without it, and 2 with it. In the years 2017 to 2019 it was 120 of 183 without it, and none with it.

**Why not put all the wages in dollars on day one?** That is safer. In 1029 of the 1344 treasuries it left more than the guard, and the 2 wages it missed were short by less than a cent, with coin still in the treasury. But it sells most of the coin at once, so it misses a rise. When ether rose by half or more within the year, as in 30 of the 71 treasuries below, the guard left 0.51 of the starting money at the median, against 0.39. When ether fell, it left 0.06, against 0.12. So the guard is for a team that expects such a rise and must not miss a wage if it does not come.

![150,000 USDT in ether from October 2025 to September 2026 at every midnight UTC, and the wages still to pay. Without the guard it is worth less than those wages for the first time on 14 November 2025, and empty on 1 July 2026. With the guard it covers them on every day. With all wages in dollars on day one it covers them too, and ends a little higher.](chart.svg)

The picture is the run submitted here: 150,000 USDT in ether from October 2025, and twelve wages of 10,000 USDT. Ether lost 35% in that year. Without the guard the treasury paid 8 of 12 wages in full, with it 12 of 12. The Engine counts the wages as a loss, so its report says -91%.

When ether rises, the order turns round. Opened in October 2023, before ether rose by 54%, the same treasury ended with 116,076 USDT without the guard, 69,737 with it and 45,786 with dollars on day one.

![The same treasury from October 2023 to September 2024. All three plans pay every wage, and the guard ends between the other two.](chart-2023.svg)

## Results

The same treasury, opened in every month from February 2020 to December 2025, on Binance prices and after fees. What was left is a share of the 150,000 USDT. Below zero is what was missing.

| 71 treasuries in ether | No guard | Guard | Dollars on day one |
|---|---|---|---|
| Missed a wage | 20 | 0 | 0 |
| Median when ether rose by half or more (30) | 0.85 | 0.51 | 0.39 |
| Median when it rose by less (11) | 0.46 | 0.25 | 0.25 |
| Median when it fell (30) | -0.05 | 0.06 | 0.12 |
| Median drawdown, wages not counted as a loss | 49% | 26% | 16% |
| Deepest drawdown, wages not counted as a loss | 67% | 56% | 50% |

The settings were chosen on these prices. So the strategy also ran once [on 20 other coins](STUDY.md#a-test-on-20-other-coins), by rules that were published before the prices of those coins were downloaded:

| 1344 treasuries in 20 other coins | No guard | Guard | Dollars on day one |
|---|---|---|---|
| Missed a wage | 555 | 2 | 2 |
| Median when the coin rose by half or more (361) | 1.47 | 0.76 | 0.59 |
| Median when it rose by less (207) | 0.31 | 0.19 | 0.24 |
| Median when it fell (776) | -0.10 | 0.03 | 0.10 |

- **The guard saved all 555 that missed a wage without it, and made 2 others miss one.** Both held FET, which lost 62% between two checks in March 2020. The guard then sold all the coin that was left. Without it both would have paid all twelve wages, because FET rose again. With a check every hour (`checkEveryHours: 1`) all 1344 paid every wage, and the median was 0.07 instead of 0.08. That was tried after the test, so the submitted setting is still one check a day. In the second test the hourly check was no better.
- **The second test went back in time,** to treasuries opened from September 2017 to January 2019. With the guard all 183 treasuries in 21 coins paid every wage, and without it 120 did not. The coin fell in 145 of them, and there dollars on day one left more than the guard: 0.09 at the median, against 0.03. Where it rose by half or more (16), the guard left 0.48, against 0.38 with the dollars and 0.41 without a guard. [What was expected, and what came out](STUDY.md#the-result-of-this-test).
- **What the guard costs.** It sells after a fall and buys back after a rise, and dollars do not rise with ether. In none of the 71 ether treasuries did it leave the most: it came second in 54 and last in 17. It left more than dollars on day one in 24 of the 30 in which ether rose by half or more, and in none of the 30 in which it fell.

## Run it

You need the .NET 10 SDK and a connection to `data.binance.vision`, Binance's public archive. There is no account, no key and no seed. The results are from release 1.0.1 of the Engine, commit `0cc833d`. From the root of the repository:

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
| Maximum drawdown | 91.61% | `result.json` | `currencies[0].maxDrawdownPercent` |
| The same, wages not counted as a loss | 20.81% | `tables/payrolls-125.csv` | `ETH 2025-10 guard drawdown_without_charges_percent` |
| Orders | 20 | `result.json` | `totalOrders` |
| Trading fees | 295.65 USDT | `result.json` | `currencies[0].totalCommissions` |
| No guard: money left | -33,737.45 USDT | `compare/eth-no-guard/result.json` | `currencies[0].endingBalance` |
| Dollars on day one: money left | 19,326.27 USDT | `compare/eth-wages-in-dollars/result.json` | `currencies[0].endingBalance` |

## A second calculation

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-payroll/check.py
```

This works out all six runs of this folder again, without the Engine and without .NET, and compares every order, wage, hourly balance and total with the `result.json` files. It is one file of plain Python, 3.9 or later. The account, the fills and the rule are written out in it a second time, and it shares no code with the Engine or the strategy. With `--tables` it does the same for all 17096 rows of the 16 tables, from 94 MB of prices, in about three minutes. It has the same author, so it can find a slip in the code or in a table, but not a mistake in the idea.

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

The settings are in the `payload` of `backtest.json`. The wages stand in two places there: the strategy saves up for `wage`, and the venue module takes `amount`. Dollars on day one is the guard set for a fall of 100%, without its margin of 2%.

## Assumptions and limits

- **It has never traded real money.** It has run in backtests, and for a few minutes [on live prices](LIVE.md) with simulated fills. [Before a real account](LIVE.md#before-a-real-account) there is more to do.
- **A fall of more than half between two checks can cost wages.** The ten coins that the settings were chosen on fell by 48% at most, and all 695 treasuries paid every wage. Some had little to spare: one in SOL ended with 304 USDT.
- **It protects only while it runs,** and [leaves no order at the venue](STUDY.md#how-the-settings-were-chosen).
- **Wages are due at 00:00 UTC on the first of the month.** In the backtest a venue module in this folder takes them. On a live venue you have to take each wage out yourself.
- **Dollars earn nothing** while they wait for a payday, and 1 USDT counts as one dollar.
- **Fees are 0.1%** and every order is a market order. A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high (`barExecution: ohlcPath`). An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`).

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-payroll/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine, the tool, and the figures in the tables of both pages.
