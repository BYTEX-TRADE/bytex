# 695 treasuries, the settings, and two tests

The [README](README.md) is about a treasury in ether. Here the same treasury is opened in every month from February 2020 to December 2025, for ten coins, without the guard → with it. SOL starts in September 2020 and AVAX in October, the first whole month in which they have prices. The treasury starts with 1.25 times the wages of its year, as in `backtest.json`, and then again with 1.50 and 2.00 times. *Below zero* counts the treasuries that could not pay a wage in full. Money left is a share of the 150,000 USDT.

| Group | Setting | Runs | Below zero | Mean | Median | Worst tenth | Better off percent | File |
|---|---|---|---|---|---|---|---|---|
| ETH | 1.25 times the wages | 71 | 20 → 0 | 1.27 → 0.79 | 0.43 → 0.23 | -0.22 → 0.04 | 33.8 | `tables/payrolls-125-summary.csv` |
| BTC ETH BNB SOL | 1.25 times the wages | 277 | 73 → 0 | 2.61 → 1.61 | 0.38 → 0.23 | -0.22 → 0.03 | 33.2 | `tables/payrolls-125-summary.csv` |
| other coins | 1.25 times the wages | 418 | 155 → 0 | 2.47 → 1.51 | 0.18 → 0.11 | -0.26 → 0.02 | 45.5 | `tables/payrolls-125-summary.csv` |
| all coins | 1.25 times the wages | 695 | 228 → 0 | 2.52 → 1.55 | 0.26 → 0.15 | -0.24 → 0.02 | 40.6 | `tables/payrolls-125-summary.csv` |
| all coins since 2023 | 1.25 times the wages | 360 | 99 → 0 | 0.53 → 0.38 | 0.28 → 0.18 | -0.17 → 0.03 | 38.6 | `tables/payrolls-125-summary.csv` |
| all coins | 1.50 times the wages | 695 | 152 → 0 | 2.80 → 2.31 | 0.40 → 0.31 | -0.14 → 0.03 | 34.1 | `tables/payrolls-150-summary.csv` |
| all coins | 2.00 times the wages | 695 | 66 → 0 | 3.14 → 2.99 | 0.58 → 0.53 | 0.00 → 0.04 | 19.9 | `tables/payrolls-200-summary.csv` |

A tenth of the treasuries ended at or below the *worst tenth*. *Better off percent* is the share of treasuries that the guard left with more money than they had without it. The means of the groups with other coins are mostly about a few treasuries: with 1.25 times the wages 67 of the 695 grew too large to be sold in an hour, and they hold 73% of all the money left without the guard and 71% with it. Every coin has its own row in the summaries, and every run in the tables they were made from.

## 71 treasuries in ether

The settings were chosen on these prices. *Sold once* is the guard with its first sale only (`rebalance: false`): after that it sells coin just for the next wage, as a treasury without a guard does.

| 71 treasuries in ether | No guard | Sold once | Guard | Dollars on day one |
|---|---|---|---|---|
| Missed a wage | 20 | 5 | 0 | 0 |
| Median when ether rose by half or more (30) | 0.85 | 0.54 | 0.51 | 0.39 |
| Median when it rose by less (11) | 0.46 | 0.28 | 0.25 | 0.25 |
| Median when it fell (30) | -0.05 | 0.06 | 0.06 | 0.12 |
| Median drawdown, wages not counted as a loss | 49% | 28% | 26% | 16% |
| Deepest drawdown, wages not counted as a loss | 67% | 55% | 56% | 50% |

Next to no guard and dollars on day one, the guard left the most in none of the 71: it came second in 54 and last in 17. It left more than the dollars in 24 of the 30 in which ether rose by half or more, and in none of the 30 in which it fell. It left more than the treasury that sold once in 33 of the 71.

All 36 ether treasuries opened since 2023 paid every wage with the guard, and 10 of them ran out of money without it. The guard left less than no guard in 23 of the 36, and less than dollars on day one in 21. In those years ether never fell by more than 15% from one daily check to the next, so they did not test the 50%.

## A test on 20 other coins

The settings were chosen on the prices they are shown on. So the strategy also ran on coins that no run and no model of it had used. The rules of this test were published on 26 December 2026, in commit `6182b89` of the pull request, before the hourly prices of these coins were downloaded. Looked up until then were their turnover in January 2020, the last month with prices, and the price and size steps of today.

### The rules

- **The coins** are the 20 USDT pairs with the largest turnover on Binance's spot market in January 2020, the month before the first treasury. The 14 coins of the first model are left out, and so are pairs of dollars or euros and leveraged tokens. `tables/volume-2020-01.csv` ranks all 96 pairs of that month. The 20 are BCH, ETC, EOS, DASH, TRX, ZEC, XLM, BTT, ATOM, VET, XMR, NEO, ONT, XTZ, WIN, QTUM, IOST, IOTA, FET and BAT.
- **Coins that Binance has removed since stay in:** BTT (last prices in January 2022), XMR (February 2024) and EOS (May 2025). Such a treasury sells its coin at the last price, and the money must cover the wages still to come.
- **Nothing is changed.** The strategy and `backtest.json` are the ones of the tables above: 150,000 USDT, twelve wages of 10,000 USDT, and a treasury for every month from February 2020 to December 2025 on whose first day the coin was traded.
- **What counts** is how many treasuries cannot pay a wage in full: without the guard, with it, and with all wages in dollars on the first day. The test runs once. A run that fails is reported as well.
- **What is expected:** with the guard a wage is missed only where the coin loses more than half of its value from one check to the next, or where its market is too thin to sell in time. If one is missed for any other reason, the rules have a fault.

The years are the same as above, and so are the crashes of the whole market. This is a test on other coins, not on another time. [That one](#a-test-on-2017-to-2019) comes next.

### The result

| Group | Setting | Runs | Below zero | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|---|
| all 20 coins | 1.25 times the wages | 1344 | 555 → 2 | 0.74 → 0.48 | 0.09 → 0.08 | -0.28 → 0.01 | `tables/test-payrolls-125-summary.csv` |
| all 20 coins | dollars on day one | 1344 | 2 | 0.35 | 0.16 | 0.05 | `tables/test-wages-in-dollars-summary.csv` |
| all 20 coins since 2023 | 1.25 times the wages | 655 | 258 → 0 | 0.34 → 0.28 | 0.09 → 0.09 | -0.23 → 0.02 | `tables/test-payrolls-125-summary.csv` |
| all 20 coins since 2023 | dollars on day one | 655 | 1 | 0.24 | 0.17 | 0.06 | `tables/test-wages-in-dollars-summary.csv` |
| all 20 coins | a check every hour, after the test | 1344 | 555 → 0 | 0.74 → 0.44 | 0.09 → 0.07 | -0.28 → 0.01 | `tables/test-checks-hourly-summary.csv` |
| all 20 coins | sold once, after the test | 1344 | 555 → 304 | 0.74 → 0.48 | 0.09 → 0.14 | -0.28 → -0.05 | `tables/test-sold-once-summary.csv` |

The README shows the same test by what the coin did in the year: that a coin rose or fell comes from `tables/test-no-wages.csv`, a treasury without wages, which was made after the test.

**With the guard two treasuries missed a wage, for the reason that was expected.** Both held FET, from February and from March 2020. FET fell by 62% between the checks of 12 and 13 March 2020, from 0.02830 to 0.01071 USDT. Each of the two paid eleven wages in full and was short of the twelfth. Without the guard both would have paid all twelve: on their last paydays FET stood at 9 and at 23 times that price.

| What | Value | File | Field |
|---|---|---|---|
| FET from February 2020, guard | -1,699.22 USDT | `tables/test-payrolls-125.csv` | `FET 2020-02 guard ending_balance` |
| FET from February 2020, no guard | 37,466.04 USDT | `tables/test-payrolls-125.csv` | `FET 2020-02 none ending_balance` |
| FET from March 2020, guard | -3,938.96 USDT | `tables/test-payrolls-125.csv` | `FET 2020-03 guard ending_balance` |
| FET from March 2020, no guard | 343,160.34 USDT | `tables/test-payrolls-125.csv` | `FET 2020-03 none ending_balance` |

- **A check every hour would have saved both.** `checkEveryHours` is a setting of the strategy, and 1 was tried because of this result. Then all 1344 treasuries paid every wage. It left less than one check a day in 1022 of them, and had 135 orders in a treasury at the median, not 48. It was chosen after the test, on the same prices, so it is no test itself, and the submitted run keeps one check a day.
- **No other coin lost more than half between two checks.** The next deepest falls were 49%, VET, and 48%, IOST, both on 13 March 2020.
- **No run failed, and no order was refused.** In 33 treasuries the coin left Binance before the year was over. None of them missed a wage with the guard, and 10 did without it.
- **Selling once was not enough.** *Sold once* was run after both tests, when these prices had been seen, to show what the daily check is for. 304 of the 1344 missed a wage that way. In all of them the coin had fallen over the year, and with the guard every wage was paid. The guard left more in 568 of the 1344: in 430 of the 776 whose coin fell, and in 127 of the 361 in which it rose by half or more.
- **Dollars on day one missed a wage twice as well,** both times in WIN on the last payday. Its cash was less than a cent short, with coin still in the treasury. That plan has no margin.
- **These coins trade less.** In 721 of the 1344 treasuries the coin that was left at the end, with the guard or without it, was more than a tenth of the last hour's volume. It counts at the last price. The wages were paid from coin that was sold.
- **It is the same picture as with ether.** When the coin rose by half or more, the guard left more than dollars on day one in 267 of 361 treasuries. When it fell, the guard left less in all 776, and 540 of these ran out of money without it. With the wages not counted as a loss, the median drawdown was 56% without the guard, 29% with it and 20% with the dollars, and the deepest 90%, 90% and 84%.

These commands repeat FET, the coin with the two missed wages (82 files, 3 MB). Without `--symbols` they take all 20 (1531 files, 51 MB):

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-payroll
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --coins $entry/test-coins.csv --table --to 2025-12 --symbols FETUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --coins $entry/test-coins.csv --to 2025-12 --symbols FETUSDT --out ./reports/fet.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/test-payrolls-125.csv --actual ./reports/fet.csv
```

The options for the other tables are those [below](#other-settings). Before the first run, `test-coins.csv` got the price and size steps that the files of each coin show, in the way the [notes](#notes) describe.

## A test on 2017 to 2019

The 20 coins went through the same years as the first ten. So the strategy also runs on the years before February 2020, which no run and no model of it had used. The rules of this test were published on 29 December 2026, before the hourly prices of those years were downloaded.

### The rules of this test

- **The treasuries** are the same, opened in every month up to January 2019, the last month from which a year ends before 2020.
- **The coins** are all that had a pair with USDT on Binance's spot market by then, each from its first whole month, but not the three that are dollars themselves: TUSD, PAX and USDC. That makes 21 coins and 183 treasuries, 17 of them in ether. `test-2017-coins.csv` lists them. The coins that Binance has removed since stay in, as in the test above.
- **Nothing is changed.** The strategy and `backtest.json` are the ones of the tables above.
- **What counts** is how many treasuries cannot pay a wage in full: without the guard, with it, and with all wages in dollars on the first day. The test runs once. A run that fails is reported as well.
- **A check every hour,** which was tried because of the result of the first test, gets a test of its own here. The submitted setting stays one check a day, whatever comes out.
- **What is expected:** in ether no wage is missed with the guard. In the other coins one is missed only where the coin loses more than half of its value from one check to the next, or where its market is too thin to sell in time. If one is missed for any other reason, the rules have a fault. When the coin fell over the year, dollars on day one leave more than the guard in nearly all treasuries. When it rose by half or more, the guard leaves more in most.

That these coins rose steeply until January 2018 and lost most of it afterwards is known to everybody. What this strategy makes of the hours of those years was not. The price and size steps in `test-2017-coins.csv` are read from the files before the first run, in the way the [notes](#notes) describe.

### The result of this test

The rules above are in commit `cad2a77` of the pull request. The test ran after that, once.

| Group | Setting | Runs | Below zero | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|---|
| ETH | 1.25 times the wages | 17 | 10 → 0 | -0.08 → 0.06 | -0.19 → 0.04 | -0.40 → 0.01 | `tables/test-2017-payrolls-125-summary.csv` |
| ETH | dollars on day one | 17 | 0 | 0.11 | 0.12 | 0.03 | `tables/test-2017-wages-in-dollars-summary.csv` |
| all 21 coins | 1.25 times the wages | 183 | 120 → 0 | -0.06 → 0.11 | -0.18 → 0.04 | -0.42 → 0.01 | `tables/test-2017-payrolls-125-summary.csv` |
| all 21 coins | dollars on day one | 183 | 0 | 0.14 | 0.11 | 0.05 | `tables/test-2017-wages-in-dollars-summary.csv` |
| all 21 coins | a check every hour | 183 | 120 → 0 | -0.06 → 0.11 | -0.18 → 0.04 | -0.42 → 0.01 | `tables/test-2017-checks-hourly-summary.csv` |
| all 21 coins | sold once, after the test | 183 | 120 → 63 | -0.06 → 0.10 | -0.18 → 0.04 | -0.42 → -0.09 | `tables/test-2017-sold-once-summary.csv` |

- **With the guard no wage was missed, in ether or in any other coin.** Without it 120 of the 183 treasuries ran out of money, 10 of the 17 in ether among them. These years did not test the 50%: the deepest fall from one daily check to the next was 32%, BNB, on 16 January 2018.
- **When the coin fell, dollars on day one left more than the guard in 144 of 145 treasuries,** as expected: 0.09 at the median, against 0.03. 111 of the 145 ran out of money without a guard.
- **When it rose by half or more, the guard left more than the dollars in 13 of 16,** as expected, and more than no guard in 8: 0.48 at the median, against 0.38 and 0.41.
- **A check every hour was no better.** No wage was missed with it either. It left more than one check a day in 89 treasuries and less in 94, with 94 orders in a treasury at the median, not 41. So one check a day stays, for the same money with fewer orders.
- **Sold once** was run after the test here too. 63 of the 183 missed a wage that way, and the guard left more in 99.
- No run failed, and no order was refused. In 15 treasuries the coin left Binance before the year was over. None of them missed a wage with the guard, and 10 did without it. In 65 of the 183 the coin left at the end was too much for the last hour, with the guard or without it, and counts at the last price.

These commands repeat the ether rows (28 files, 1 MB). Without `--symbols` they take all 21 coins (383 files, 14 MB):

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-payroll
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --coins $entry/test-2017-coins.csv --table --to 2019-01 --symbols ETHUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --coins $entry/test-2017-coins.csv --to 2019-01 --symbols ETHUSDT --out ./reports/eth-2017.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/test-2017-payrolls-125.csv --actual ./reports/eth-2017.csv
```

## How likely a rise must be

In most treasuries the guard leaves more than dollars on day one when the coin rises by half or more, and less when it does not. Over all treasuries the dollars left more, in 1029 of the 1344 of the first test and in 162 of the 183 of the second. The table shows the difference between the two in the same treasury, at the median and as a share of the starting money. The fourth column is the chance of such a rise at which gain and loss are even, the last one how often it came:

| Treasuries | The guard left, with such a rise | Without it | Even at a chance of | It came in |
|---|---|---|---|---|
| 71 in ether | 0.16 more | 0.05 less | 24% | 42% |
| 1344 in the first test | 0.17 more | 0.06 less | 25% | 27% |
| 183 in the second test | 0.11 more | 0.06 less | 34% | 9% |

By the averages a chance of 8% would do in the first test. But the 112 treasuries whose coin rose fivefold or more hold more than the whole lead of the guard there. The treasuries overlap, so one rise counts in up to twelve treasuries of its coin, and how often it came in the past is no forecast.

## Other settings

The same 71 ether treasuries, with the guard set for other falls than 50%, with a check every hour, with its first sale only, and with all wages in dollars on day one:

| Group | Setting | Below zero | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|
| ETH | set for a fall of 40% | 20 → 2 | 1.27 → 0.89 | 0.43 → 0.17 | -0.22 → 0.02 | `tables/eth-worst-drop-40-summary.csv` |
| ETH | set for a fall of 50% | 20 → 0 | 1.27 → 0.79 | 0.43 → 0.23 | -0.22 → 0.04 | `tables/payrolls-125-summary.csv` |
| ETH | set for a fall of 60% | 20 → 0 | 1.27 → 0.71 | 0.43 → 0.21 | -0.22 → 0.06 | `tables/eth-worst-drop-60-summary.csv` |
| ETH | dollars on day one | 0 | 0.48 | 0.25 | 0.10 | `tables/eth-wages-in-dollars-summary.csv` |
| ETH | a check every hour | 20 → 0 | 1.27 → 0.81 | 0.43 → 0.24 | -0.22 → 0.04 | `tables/eth-checks-hourly-summary.csv` |
| ETH | sold once | 20 → 5 | 1.27 → 0.72 | 0.43 → 0.28 | -0.22 → 0.02 | `tables/eth-sold-once-summary.csv` |
| ETH since 2023 | set for a fall of 50% | 10 → 0 | 0.32 → 0.25 | 0.40 → 0.25 | -0.09 → 0.05 | `tables/payrolls-125-summary.csv` |
| ETH since 2023 | dollars on day one | 0 | 0.23 | 0.24 | 0.11 | `tables/eth-wages-in-dollars-summary.csv` |

Set for 40%, the treasuries opened in February and March 2020 ran out of money. In the mean the guard is ahead of the dollars, and nearly all of that lead comes from the 11 treasuries opened in 2020. Dollars on day one is the guard set for a fall of 100% and without its margin of 2%: it sells coin for all twelve wages at the first check, a little more later if that fell short, and keeps the rest. The runs without the guard in its file have no margin either, and are not used here.

These commands repeat the ether rows of the first table (82 files, 3 MB):

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-payroll
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --table --to 2025-12 --symbols ETHUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --to 2025-12 --symbols ETHUSDT --out ./reports/eth.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/payrolls-125.csv --actual ./reports/eth.csv
```

Without `--symbols` they take all ten coins (30 MB). For the other tables add one of these options to the `table` command, and compare with the table of that name:

| Table | Option |
|---|---|
| `payrolls-150`, `payrolls-200` | `--set strategy.wage=8333.33,charge.amount=8333.33`, or `6250` in both places |
| `eth-worst-drop-40`, `-60` | `--set strategy.worstDrop=0.40` or `0.60` |
| `eth-checks-hourly`, `test-checks-hourly` | `--set strategy.checkEveryHours=1` |
| `eth-sold-once`, `test-sold-once` | `--set strategy.rebalance=false` |
| `eth-wages-in-dollars`, `test-wages-in-dollars` | `--set strategy.worstDrop=1,strategy.safetyLine=1` |
| `eth-no-wages`, `test-no-wages` | `--set strategy.wage=0.01,charge.amount=0.01`: the treasury without wages, which grows as its coin does |

The tables of the second test have the options of the first: `test-2017-no-wages` that of `test-no-wages`, and so on. This works out the ether rows of all these tables a [second time](README.md#a-second-calculation), without the Engine:

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-payroll/check.py --tables ETH
```

## One treasury for every year

These six were opened on 1 October. The table shows what was left after the last wage, in USDT, and in brackets the deepest fall from a peak, with the wages not counted as a loss. *Ether* is what one dollar in such a treasury became in the same year if no wages were paid.

| Opened | Ether | No guard | Guard | Dollars on day one |
|---|---|---|---|---|
| 1 October 2020 | 8.24 | 936,411 (57%) | 626,752 (56%) | 246,230 (45%) |
| 1 October 2021 | 0.44 | 7,851 short (58%) | 3,220 (34%) | 12,661 (23%) |
| 1 October 2022 | 1.25 | 63,923 (33%) | 37,259 (15%) | 37,110 (8%) |
| 1 October 2023 | 1.54 | 116,076 (33%) | 69,737 (29%) | 45,786 (17%) |
| 1 October 2024 | 1.57 | 56,470 (52%) | 46,420 (30%) | 46,650 (18%) |
| 1 October 2025 | 0.65 | 33,737 short (52%) | 13,242 (21%) | 19,326 (15%) |

The rows are `ETH 2020-10` and so on in the tables. The two years with a picture in the README also have runs of their own. These are the five next to the submitted one, in a shell such as bash. The first two commands of "Run it" in the README have to have run:

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-payroll
for run in eth-no-guard eth-wages-in-dollars eth-2023 eth-2023-no-guard eth-2023-wages-in-dollars; do
  dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/compare/$run/backtest.json
  dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-payroll backtest --config $entry/compare/$run/backtest.json --output ./reports
  dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/compare/$run/result.json --actual ./reports/floorkeeper-payroll-$run/result.json
done
```

| What | Value | File | Field |
|---|---|---|---|
| 2023, no guard | 116,075.89 USDT | `compare/eth-2023-no-guard/result.json` | `currencies[0].endingBalance` |
| 2023, guard | 69,736.70 USDT | `compare/eth-2023/result.json` | `currencies[0].endingBalance` |
| 2023, dollars on day one | 45,786.17 USDT | `compare/eth-2023-wages-in-dollars/result.json` | `currencies[0].endingBalance` |

## How the settings were chosen

- **On these same prices.** Only the tests on [20 other coins](#a-test-on-20-other-coins) and on [2017 to 2019](#a-test-on-2017-to-2019) are on prices that the rules had not seen. The counts below that no table shows come from models and earlier rules, which are not in this folder.
- **50%.** A first model on daily closes took fourteen coins. There a guard set for 50% ran out of money only in years with a day that was worse than that. Three coins had one: MATIC on 12 March 2020 (52%), LUNA in May 2022 (all of its value) and FTT on 8 November 2022 (75%). With 1.50 times the wages that was 21 of 883 treasuries, and 222 without a guard. These three coins are not in the tables here, and neither is the fourteenth, DOT, which fell by 38% at most. The other ten fell by 48% at most from one check to the next: LINK, from 3.82 USDT on 12 March 2020 to 1.99 USDT a day later. Ether fell by 45% on the same day, from 194.61 to 107.82 USDT.
- **1.02.** The first model had no margin. The rule leaves gaps of up to 1% of the wages left alone, and with a low setting that was enough to miss a wage. 1.02 was tried next, and no other value.
- **The first check** an hour after the purchase came in because of one treasury out of 695, XRP from February 2021. By the first midnight the price had fallen by 22%, and the treasury did not recover from that.
- **Two days before a payday.** At first the strategy raised one wage, one day ahead. Sales fill a little below the close, so 632 of 695 treasuries were short of cash on some payday. With 1.02 wages it was still 60 of all the treasuries in the three tables, by at most an eighth of a wage. Two days ahead, with nothing bought back in those days, it was none.
- **One check a day.** A check once a week, and one that acts a day late, were tried on bitcoin only. They paid every wage as well. A check every hour was tried after the test. With it all 695 treasuries paid every wage too; that table is not here, but the option above makes it.
- **The bands** of 1% and 10% were not compared with others.
- **No stop order waits at the venue.** A model compared the guard with one that leaves a stop at the price where the treasury is still worth 1.02 times the wages left. On the ten coins the stop sold in 77 of the 695 treasuries and saved none, because none had run out of money, and the median fell from 0.15 to 0.14. So it was left out, before the test on other coins. There the same model says that it would have saved the two treasuries that missed a wage, if it had filled near its price in that crash. A rule chosen on the result of the test would need a test of its own.

## Notes

- If the backtest stops with `No venue behaviour called 'floorkeeper.monthlyCharge'`, the plugin has not been built: step 2 of the README.
- The log shows the numbers behind every order, in a backtest too: `check 2025-10-01T02:00Z coin 35.7965 cash 1281.28 wages left 120000 cushion 1.2525 cash needed 94498.35: sell 22.3919 coin, buy 0 coin`.
- With less than 1.02 times the wages the guard sells all of the coin at the first check. With 2.04 times or more it needs no cash beyond the next wage.
- A venue can refuse a sale, or cancel what its order book cannot take. Then the strategy checks again with every candle until the sale is done. A refused purchase waits for the next day.
- Of a coin that dies in a day only the cash remains. In the run of 2025 it covers 79% of the wages after the first check.
- Some treasuries grew too large to be sold within a tenth of the last hour's volume, with the guard or without it: 67, 82 and 107 in the three tables. They count at the last price and are marked `open_at_end`.
- With a thin coin the purchase that opens a treasury takes longer than an hour, more than six days with DOGE in April 2020. The first check comes after it.
- Every coin has one price step and one size step for all years. The price step is the finest that its hourly candles show in these years, the size step that of the month with the coarsest. BNB is the exception: its size step is 0.001, and was 0.01 until August 2020.
- After a change of the coin, `start` or `end`, run the `data` command again with `--record`, which adds the checksums of the new files. A longer run without that step goes on after the last price, and does not say so.
- If the Engine has changed since release 1.0.3, `git restore --source 861579d4de8e525087ecb58f7569b8584a2b1ac3 -- src` brings back the version of these results.
- After a backtest that stopped, `verify` reads the report of an earlier run, if there is one.
- `--plugins` wants the folder of one entry. With two of them in `./plugins`, the Engine finds the module twice and stops.
