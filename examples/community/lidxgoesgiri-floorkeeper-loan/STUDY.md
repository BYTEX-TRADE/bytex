# 687 loans: what the guard brings, what it costs, and where it fails

The [README](README.md) is about bitcoin. Here the loan of `backtest.json` is opened in every month from February 2020 to December 2025, for ten coins, without the guard → with it. BNB starts in March 2020, DOGE in August, SOL and AVAX in October: the first whole month in which both of their markets have prices. Money left is a share of your own 10,000 USDT: at 1.00 you have it all back, below zero the coin no longer covers the loan.

| Group | Runs | Liquidated | Below zero | Mean | Median | Worst tenth | Better off percent |
|---|---|---|---|---|---|---|---|
| BTC | 71 | 25 → 0 | 0 → 0 | 2.38 → 2.29 | 1.67 → 1.37 | 0.23 → 0.47 | 42.3 |
| BTC ETH BNB SOL | 275 | 129 → 2 | 0 → 2 | 5.65 → 5.48 | 0.59 → 0.99 | 0.21 → 0.33 | 46.5 |
| other coins | 412 | 257 → 74 | 35 → 72 | 4.72 → 4.22 | 0.24 → 0.80 | 0.04 → -0.16 | 45.1 |
| all coins | 687 | 386 → 76 | 35 → 74 | 5.09 → 4.73 | 0.25 → 0.87 | 0.11 → -0.03 | 45.7 |
| BTC since 2023 | 36 | 8 → 0 | 0 → 0 | 2.04 → 1.72 | 2.20 → 1.67 | 0.25 → 0.61 | 36.1 |
| BTC ETH BNB SOL since 2023 | 144 | 58 → 0 | 0 → 0 | 1.94 → 1.93 | 1.12 → 1.09 | 0.22 → 0.45 | 45.8 |

A tenth of the loans ended at or below the worst tenth. The last column is the share of loans that the guard left with more money; the other 58% of the Bitcoin loans ended with less. Every coin has its own row in `tables/loans-summary.csv`, and every run in `tables/loans.csv`.

## Where it fails

76 loans were liquidated with the guard on.

- **71 of them went in one hour on 10 October 2025,** when XRP, DOGE, ADA, LINK, LTC and AVAX fell by 53% to 68% from the last check: more than the 50% the guard was set for. Of the 72 loans that were open in these coins, one survived. 70 of the 71 ended below zero, and 60 left less than the same loan without the guard. A guarded loan holds until a lower price, and is sold there.
- **The other five** (2 ETH, 2 LINK, 1 DOGE) went in hours with a price spike. The Engine takes one market through its hour before the other, so the coin and its hedge do not move together inside that hour. The worst guarded loan of all is one of them: Ethereum from February 2020 ended 8,498 USDT below zero, and without the guard 1,075 USDT were left. When only the close of every hour counts, none of the 687 guarded loans is liquidated, against 358 without the guard (`tables/loans-close-only-summary.csv`).
- **How far the coin alone may fall** is 1 - 1/cushion. In the main run that went from 37% at the opening to 29% on 1 August 2026.
- **A guard that sells coin does better there:** 19 of the 687 were liquidated with it, and 9 ended below zero.

## A test on 2017 to 2019

The settings were chosen on prices from February 2020 on. So the strategy also runs on the years before, which no run and no model of it had used. The rules of this test were published on 29 December 2026, before the hourly prices of those years were downloaded.

### The rules

- **The loans** are the same, opened in every month up to January 2019, the last month from which a year ends before 2020. The coins are those of the ten above that had a pair with USDT on Binance's spot market by then, each from its first whole month: Bitcoin and Ethereum from September 2017, BNB from December 2017, LTC from January 2018, ADA from May and XRP from June 2018. That makes 78 loans, 17 of them in Bitcoin.
- **The contract is a stand-in.** Binance's archive has prices of the perpetual contracts from January 2020 on. Here the contract trades at the prices of the coin and within its volume, and no funding is paid. The 71 Bitcoin loans above show how much that changes: with the stand-in none of them is liquidated either, and the median is 1.31 instead of 1.37 (`tables/btc-stand-in-summary.csv`). It cannot show a contract whose price leaves that of the coin.
- **Nothing is changed.** The strategy and `backtest.json` are the ones of the tables above.
- **What counts** is how many loans are liquidated without the guard and with it, and what they leave, next to selling coin instead of going short and to no loan. The claim is about Bitcoin. The test runs once. A run that fails is reported as well.
- **What is expected:** with the guard no Bitcoin loan is liquidated. In nearly all years in which bitcoin fell, the guard leaves more than no guard and more than selling coin. In nearly all in which it rose by half or more, it leaves less than no guard. A guarded loan in another coin is liquidated only where the coin loses more than half of its value from one check to the next, where one market goes through an hour before the other, or where the market is too thin for the order. If one goes for any other reason, the rules have a fault.

That bitcoin rose steeply in 2017 and lost most of it in 2018 is known to everybody. What this strategy makes of the hours of those years was not. The price and size steps in `test-2017-coins.csv` are read from the files before the first run, in the way the [notes](#notes) describe.

### The result

The rules above are in commit `c422099` of the pull request, word for word except for the two medians in them, which stood at 1.37 and 1.43. The test ran after that, once. Then [the Engine changed](#the-engine-changed-after-the-test), and the strategy with it. These are the same loans with the version in this folder:

| Group | Setting | Runs | Liquidated | Below zero | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|---|---|
| BTC | as submitted | 17 | 13 → 0 | 0 → 0 | 0.67 → 0.88 | 0.24 → 0.93 | 0.20 → 0.27 | `tables/test-2017-loans-summary.csv` |
| BTC | sells coin, never a short | 17 | 13 → 0 | 0 → 0 | 0.67 → 0.96 | 0.24 → 0.97 | 0.20 → 0.14 | `tables/test-2017-sell-coin-summary.csv` |
| BTC | no loan | 17 | 0 | 0 | 1.09 | 1.24 | 0.33 | `tables/test-2017-no-loan-summary.csv` |
| all 6 coins | as submitted | 78 | 64 → 0 | 0 → 0 | 0.56 → 0.79 | 0.24 → 0.58 | 0.20 → 0.14 | `tables/test-2017-loans-summary.csv` |
| all 6 coins | sells coin, never a short | 78 | 64 → 2 | 0 → 2 | 0.56 → 0.75 | 0.24 → 0.51 | 0.20 → 0.04 | `tables/test-2017-sell-coin-summary.csv` |
| all 6 coins | no loan | 78 | 0 | 0 | 0.96 | 0.76 | 0.22 | `tables/test-2017-no-loan-summary.csv` |
| all 6 coins | only the close of every hour, after the test | 78 | 64 → 0 | 0 → 0 | 0.56 → 0.79 | 0.24 → 0.60 | 0.21 → 0.14 | `tables/test-2017-loans-close-only-summary.csv` |

The same 17 Bitcoin loans by what bitcoin did in the year, next to a guard that sells coin and to no loan. The table shows what was left after a year, as a multiple of your own money:

| 17 Bitcoin loans of the test | Without the guard | With the guard | A guard that sells coin | No loan, half the coin sold |
|---|---|---|---|---|
| Sold by the lender | 13 | 0 | 0 | 0 |
| Median when bitcoin rose by half or more (4 loans) | 2.32 | 1.52 | 1.90 | 1.77 |
| Median when it rose by less (6 loans) | 0.23 | 1.06 | 1.05 | 1.33 |
| Median when it fell (7 loans) | 0.24 | 0.33 | 0.21 | 0.40 |
| Median of all 17 | 0.24 | 0.93 | 0.97 | 1.24 |
| Average of all 17 | 0.67 | 0.88 | 0.96 | 1.09 |
| The worst loan left | 0.18 | 0.20 | 0.09 | 0.26 |
| Maximum drawdown, median (deepest) | 79.8% (92.3%) | 72.6% (87.7%) | 78.8% (94.5%) | 68.5% (81.9%) |

- **With the guard no Bitcoin loan was liquidated,** as expected. Without it 13 of the 17 were, 7 of them between 19 and 24 November 2018.
- **When bitcoin fell, the guard left more than no guard in 5 of 7 loans. The rules expected that in nearly all.** The loan from November 2017 stayed open without the guard as well, and there the short only cost money. The one from January 2018 was sold on 2 February 2018 without the guard, and left 0.24. With the guard it stayed open for the rest of the fall, and left 0.20. Next to selling coin the guard was ahead in 6 of the 7.
- **When bitcoin rose by half or more, the guard left less than no guard in 3 of 4,** as expected. The fourth, from July 2018, was liquidated without the guard on 24 November 2018.
- **In the 5 other coins none of the 61 guarded loans was liquidated, against 51 without the guard.** The version that was tested lost 3 of them, [below](#the-engine-changed-after-the-test).
- **Selling half of the coin instead of borrowing left more** than the guarded loan in 16 of the 17 Bitcoin loans, 3 of the 4 in which bitcoin rose by half or more among them, and in 74 of all 78. In these years it did not pay to borrow.
- No run failed, and no order was refused. At the end 6 guarded loans were too large to be sold within a tenth of the last hour's volume. They count at the last price.

These commands repeat the Bitcoin rows (28 files, 1 MB). Without `--symbols` they take all six coins (144 files, 6 MB):

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-loan
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --coins $entry/test-2017-coins.csv --table --to 2019-01 --symbols BTCUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --coins $entry/test-2017-coins.csv --to 2019-01 --symbols BTCUSDT --out ./reports/btc-2017.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/test-2017-loans.csv --actual ./reports/btc-2017.csv
```

### The Engine changed after the test

Release 1.0.2 of the Engine brought two new rules for margin, and the strategy had to follow both:

- **A position may no longer have to keep more margin than it started with.** The lender's limit is 20% of the value of the coin, so the coin now ties up a fifth of its value as margin. Before that it was a tenth, by the leverage of 10. This is `marginInit` in the sheets with the terms of the markets.
- **A loss on paper is taken off the free margin.** The strategy now does the same before it decides whether a larger short fits.

Its settings are the same. But there is less free margin, so the rule that sells coin to free some acts more often: in 40 of the 71 Bitcoin loans instead of 17, and in all 17 of the test instead of 5. The tables of the tested version are in commit `7134f03` of the pull request. This is what came out of both:

| Loans | With the guard | As tested, release 1.0.1 | This folder |
|---|---|---|---|
| 17 Bitcoin loans of the test | liquidated | 0 | 0 |
| 17 Bitcoin loans of the test | median | 0.82 | 0.93 |
| 17 Bitcoin loans of the test | selling half left more in | 17 | 16 |
| 17 Bitcoin loans of the test | the guard sold some coin in | 5 | 17 |
| 71 Bitcoin loans from 2020 on | liquidated | 0 | 0 |
| 71 Bitcoin loans from 2020 on | median | 1.43 | 1.37 |
| 71 Bitcoin loans from 2020 on | selling half left more in | 37 | 37 |
| 71 Bitcoin loans from 2020 on | the guard sold some coin in | 17 | 40 |

The change came from the Engine and not from the test, but it was made when the result of the test was known. The test is what the first column of numbers says.

The rule that sells coin when no short is enough has little left to do. Without it the tested version would have lost 8 more of the 78 loans of the test, all in other coins. In the tables of this folder it comes up in one loan: the rule on margin sells coin before the cushion gets that low.

In the other coins the tested version lost 3 of the 61 loans of the test, for the reason that its rules name: the Engine takes one market through an hour before the other. The three were ETH from June 2018, BNB from August 2018 and LTC from June 2018, each in an hour of April or May 2019 in which the price rose by 7% to 10%. Coin and contract have the same prices in the test, so only this can part them. With the tested version these loans were short on 93% to 98% of their coin in that hour. With this one they had sold some of the coin by then, were short on 56% to 65% of the rest, and stayed open.

## Other settings, and no loan

| Group | Setting | Liquidated | Below zero | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|---|
| BTC | set for a fall of 40% | 25 → 0 | 0 → 0 | 2.38 → 2.46 | 1.67 → 1.31 | 0.23 → 0.41 | `tables/btc-worst-drop-40-summary.csv` |
| BTC since 2023 | set for a fall of 40% | 8 → 0 | 0 → 0 | 2.04 → 1.92 | 2.20 → 1.72 | 0.25 → 0.55 | `tables/btc-worst-drop-40-summary.csv` |
| BTC | set for a fall of 60% | 25 → 0 | 0 → 0 | 2.38 → 1.97 | 1.67 → 1.44 | 0.23 → 0.51 | `tables/btc-worst-drop-60-summary.csv` |
| BTC | leverage of 5 | 25 → 0 | 0 → 0 | 2.38 → 2.29 | 1.67 → 1.37 | 0.23 → 0.46 | `tables/btc-leverage-5-summary.csv` |
| SOL | no limit on funding | 45 → 11 | 0 → 0 | 10.45 → 8.39 | 0.24 → 0.56 | 0.15 → 0.06 | `tables/sol-no-funding-limit-summary.csv` |
| BTC | a contract without funding | 25 → 0 | 0 → 0 | 2.38 → 2.12 | 1.67 → 1.31 | 0.23 → 0.46 | `tables/btc-stand-in-summary.csv` |
| BTC | a short that pays 0.01% every 8 hours | 25 → 0 | 0 → 0 | 2.38 → 1.87 | 1.67 → 1.16 | 0.23 → 0.41 | `tables/btc-short-pays-summary.csv` |
| BTC | sells coin, never a short | 25 → 0 | 0 → 0 | 2.38 → 2.11 | 1.67 → 1.51 | 0.23 → 0.33 | `tables/sell-coin-summary.csv` |
| all coins | sells coin, never a short | 386 → 19 | 35 → 9 | 5.09 → 4.45 | 0.25 → 0.95 | 0.11 → 0.13 | `tables/sell-coin-summary.csv` |
| BTC | no loan | 0 | 0 | 1.82 | 1.48 | 0.54 | `tables/no-loan-summary.csv` |
| all coins | no loan | 2 | 2 | 3.55 | 1.06 | 0.35 | `tables/no-loan-summary.csv` |

**Next to selling coin.** In the 29 loans in which bitcoin fell, the short left more every time. In the other 42 it left more in 14. Repaying a dollar lowers the liquidation price at once, so a guard that sells coin needs the smaller trade. It keeps more of the risk, which helps in a rise and hurts in a fall.

**Next to no loan.** Without a loan you hold the same 10,000 USDT in the coin: what is left of it after half has been sold. When bitcoin rose by half or more, the guarded loan left more than that in 34 of 35 loans, and less than the loan without the guard in 33. When it fell, it left more than the loan without the guard in 28 of 29. Selling half left more than the guarded loan in all 36 loans without such a rise, and had the smaller drawdown in all 71. The guard keeps a loan open; it does not make borrowing safer than not borrowing. In many countries selling coin is taxed and borrowing against it is not; no tax is counted here.

The two liquidations without a loan are LINK on 12 March 2020. Its spot price touched 0.0001 USDT for a moment. The coin had cost 18 and 65 USDT more than the 10,000 USDT, in fees and because the purchase filled above the close, and the Engine counts that as a debt.

These commands repeat the Bitcoin rows of the first table (246 files, 7 MB):

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-loan
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --table --to 2025-12 --symbols BTCUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --to 2025-12 --symbols BTCUSDT --out ./reports/btc.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/loans.csv --actual ./reports/btc.csv
```

Without `--symbols` they take all ten coins (58 MB). For the other tables add one of these options to the `table` command, and compare with the table of that name. A table of the test has the option of the one without `test-2017-` in its name:

| Table | Option |
|---|---|
| `btc-worst-drop-40`, `btc-worst-drop-60` | `--set strategy.worstDrop=0.40` or `0.60` |
| `btc-leverage-5` | `--set venue.defaultLeverage=5` |
| `sol-no-funding-limit` | `--set strategy.maxFundingPerDay=1`, and `--symbols SOLUSDT` in the first two commands |
| `btc-stand-in`, `btc-short-pays` | `--coins $entry/stand-in-coins.csv` or `short-pays-coins.csv`, in the first two commands |
| `sell-coin` | `--set strategy.maxFundingPerDay=0` |
| `no-loan` | `--set strategy.openingLtv=0,charge.amount=0` |
| `loans-close-only` | `--set venue.barExecution=closeOnly` |

## The other runs

The five other runs of this folder, in a shell such as bash. The first two commands of "Run it" in the README have to have run:

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-loan
for run in btc-no-guard sol-2022 sol-2022-no-guard btc-2020 btc-2020-no-guard; do
  dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/compare/$run/backtest.json
  dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-loan backtest --config $entry/compare/$run/backtest.json --output ./reports
  dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/compare/$run/result.json --actual ./reports/floorkeeper-loan-$run/result.json
done
```

| What | Value | File | Field |
|---|---|---|---|
| Bitcoin 2025 without the guard, maximum drawdown | 78.96% | `compare/btc-no-guard/result.json` | `currencies[0].maxDrawdownPercent` |
| Bitcoin 2025, no loan, maximum drawdown | 53.80% | `tables/no-loan.csv` | `BTC 2025-10 none max_drawdown_percent` |
| Solana 2022 | 8,030.18 USDT | `compare/sol-2022/result.json` | `currencies[0].endingBalance` |
| Its maximum drawdown | 89.35% | `compare/sol-2022/result.json` | `currencies[0].maxDrawdownPercent` |
| Its lowest point, 29 December 2022 | 1,257.89 USDT | `compare/sol-2022/result.json` | `equityCurves.USDT[1581].equity` |
| Solana 2022 without the guard | 2,056.75 USDT | `compare/sol-2022-no-guard/result.json` | `currencies[0].endingBalance` |
| Its maximum drawdown | 84.23% | `compare/sol-2022-no-guard/result.json` | `currencies[0].maxDrawdownPercent` |
| Solana 2022, no loan | 11,601.57 USDT | `tables/no-loan.csv` | `SOL 2022-11 none ending_balance` |
| Its maximum drawdown | 78.24% | `tables/no-loan.csv` | `SOL 2022-11 none max_drawdown_percent` |
| Bitcoin 2020 | 31,884.58 USDT | `compare/btc-2020/result.json` | `currencies[0].endingBalance` |
| Its maximum drawdown | 71.37% | `compare/btc-2020/result.json` | `currencies[0].maxDrawdownPercent` |
| Bitcoin 2020 without the guard | 47,361.69 USDT | `compare/btc-2020-no-guard/result.json` | `currencies[0].endingBalance` |
| Its maximum drawdown | 65.02% | `compare/btc-2020-no-guard/result.json` | `currencies[0].maxDrawdownPercent` |
| Bitcoin 2020, no loan | 28,980.84 USDT | `tables/no-loan.csv` | `BTC 2020-12 none ending_balance` |
| Its maximum drawdown | 54.80% | `tables/no-loan.csv` | `BTC 2020-12 none max_drawdown_percent` |
| The worst guarded loan, Ethereum 2020 | -8,498.00 USDT | `tables/loans.csv` | `ETH 2020-02 guard ending_balance` |
| The same loan without the guard | 1,074.58 USDT | `tables/loans.csv` | `ETH 2020-02 none ending_balance` |

The guarded Solana loan had sold almost half of its coin on 9 November 2022, because the short cost too much, and the strategy never buys coin back. Seven weeks later it was down to 1,258 USDT, less than the 2,057 left without the guard. In the Bitcoin loan of 2020 the short cost about two thirds of the difference to the loan without the guard. The rest is coin that was sold to free margin before the price had risen further.

## A second calculation

`check.py` works out the six runs of this folder again, without the Engine and without .NET, and compares every order, payment, hourly balance and total with the `result.json` files. It is one file of plain Python, 3.9 or later. The account, the fills and the rule are written out in it a second time, and it shares no code with the Engine or the strategy. It has the same author, so it can find a slip in the code or in a table, but not a mistake in the idea.

With `--tables` it does the same for all 6956 rows of the 14 tables, from 63 MB of prices, in about three minutes. This takes only the Bitcoin rows:

```sh
python3 examples/community/lidxgoesgiri-floorkeeper-loan/check.py --tables BTC
```

## How the settings were chosen

- **On these same prices.** A first model of the loans, with the same coins and years, compared falls of 30%, 40% and 50%, a safety line of 1.02, 1.10, 1.20 and 1.35 floors, and one check a day with one every four hours. A fall of 50%, a line of 1.10 and four hours left the fewest loans liquidated. Only the [test on 2017 to 2019](#a-test-on-2017-to-2019) is on prices that the settings had not seen.
- **50%** is also the first round number above the deepest fall in four hours that BTC, ETH, BNB and SOL saw on the spot market from February 2020 to the end of 2022: 46%, Solana on 19 May 2021. Their perpetual contracts fell by up to 53%. The `data` command prints these falls with `--table --to 2022-01`.
- **40%** is what the same step gives for Bitcoin alone: in those years it fell by 35% on the spot market and by 38% in the contract. The row "BTC since 2023" above is that guard on the 36 loans opened later. It left 25 of them with less money than no guard did. Only the fall comes from the older prices. The line of 1.10 and the four hours stayed as they were, and the later prices had been seen by the time these loans were counted.
- **The four coins** were grouped after October 2025. By the end of 2022 XRP, ADA, LTC and AVAX would have passed the same test, and all four failed later. The claim of this entry is Bitcoin; the other nine coins show where it breaks.
- **The limit on funding** came after Solana loans in the table had been liquidated. Without it that happens to 11 of the 63 guarded ones, all opened before 2023. In the first model limits of 0.3%, 0.5% and 1% a day left equally few loans liquidated.
- **Selling coin when no short is enough** is the last rule, from 29 December 2026. It came out of the table in which the short pays 0.01% every eight hours. There an earlier version lost two of the 71 Bitcoin loans, on 26 and 27 December 2020, while the price rose: it had less than the safety line left and was short on all of its coin. Then a rise brings the loan nothing, and the lender's margin grows with the price. With the rule neither was lost. In the version of this folder it comes up in one loan of that table, Bitcoin from February 2020, and in no other table.
- **The bands** of 1% and 9% were not compared with others. Coin is sold only when that is more than 1% of the floor as well.

## Notes

- If the backtest stops with `No venue behaviour called 'floorkeeper.monthlyCharge'`, the plugin has not been built: step 2 of the README.
- The log shows the numbers behind every order: `check 2025-10-01T02:00Z coin 0.17507 owed 10025.91 cushion 1.6002 short 0 wanted 0.0657: sell 0.066 perp, buy 0 perp, sell 0 coin`.
- With a cushion of 2.20 or more there is no short.
- The coin ties up a fifth of its value as margin (`marginInit` in the sheets), and a short a tenth, by the leverage of 10 (`defaultLeverage`). That decides when the margin rule sells coin, not the size of the short.
- After a restart the strategy knows about the loan from what it saved through the Engine, or else from the coin that the Engine still reports as its position. With neither it opens a new one. It does not count the funding that was paid while it was stopped.
- The strategy takes every position and order in its two markets for its own. Trade nothing else there from the same account.
- Twelve loans could not be sold in full within a tenth of the last hour's volume. They count at the last price and are marked `open_at_end`.
- Every market has one price step and one size step for all years. The price step is the finest that its hourly candles show in these years, the size step that of the month with the coarsest. The spot market of BNB is the exception: its size step is 0.001, and was 0.01 until August 2020. A contract that trades at the prices of the coin has the price step of the coin and the size step of the real contract.
- After a change of the coin, `start` or `end`, run the `data` command again with `--record`, which adds the checksums of the new files. A longer run without that step goes on after the last price, and does not say so.
- If the Engine has changed since release 1.0.3, `git restore --source 861579d4de8e525087ecb58f7569b8584a2b1ac3 -- src` brings back the version of these results.
- After a backtest that stopped, `verify` reads the report of an earlier run, if there is one.
- `--plugins` wants the folder of one entry. With two of them in `./plugins`, the Engine finds the module twice and stops.
