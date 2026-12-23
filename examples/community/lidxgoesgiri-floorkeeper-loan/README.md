# Floorkeeper: keep a coin-backed loan open through a crash

You hold bitcoin and borrow dollars against it. If the price falls far enough, the lender sells your coin at the bottom. This strategy opens such a loan. Every four hours it then sizes a short position in the perpetual contract so that the coin and the contract could both fall by half before the next check and the loan would still be open.

One year of real prices for each loan, with 10,000 USDT of your own and 10,000 USDT borrowed:

| Loan opened | Without the guard | With the guard |
|---|---|---|
| Bitcoin, 1 October 2025 | liquidated on 3 February 2026, 2,532 USDT left | 6,213 USDT left |
| Solana, 1 November 2022 | liquidated on 8 November 2022, 2,057 USDT left | 8,190 USDT left |
| Bitcoin, 1 December 2020 | 47,362 USDT left | 29,498 USDT left |

The last row is what the protection costs: when the coin nearly triples, the short loses money. The first loan is `backtest.json`, the others are in `compare/`. [Further down](#a-loan-opened-in-every-month) the same loan is opened in every month since 2020, for ten coins.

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

The last command prints `match`, or names the first order, fill, payment or balance that differs. If step 3 stops with `No venue behaviour called 'floorkeeper.monthlyCharge'`, step 2 has not been run. After a step 3 that stopped, `verify` reads the report of an earlier run, if there is one. `--plugins` wants the folder of one entry: with two of them in `./plugins`, the Engine finds the module twice and stops.

The results come from Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, release 1.0.1. If the Engine has changed since, `git restore --source 0cc833dadc17d5e616a2109f1c7f184541184ab8 -- src` brings that version back.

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
| Its maximum drawdown | 78.96% | `compare/btc-no-guard/result.json` | `currencies[0].maxDrawdownPercent` |
| Its liquidations | 1 | `compare/btc-no-guard/result.json` | `liquidations` |
| Solana 2022 | 8,189.65 USDT | `compare/sol-2022/result.json` | `currencies[0].endingBalance` |
| Solana 2022 without the guard | 2,056.75 USDT | `compare/sol-2022-no-guard/result.json` | `currencies[0].endingBalance` |
| Bitcoin 2020 | 29,497.67 USDT | `compare/btc-2020/result.json` | `currencies[0].endingBalance` |
| Bitcoin 2020 without the guard | 47,361.69 USDT | `compare/btc-2020-no-guard/result.json` | `currencies[0].endingBalance` |

The other five runs, in a shell such as bash:

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-loan
for run in btc-no-guard sol-2022 sol-2022-no-guard btc-2020 btc-2020-no-guard; do
  dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/compare/$run/backtest.json
  dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-loan backtest --config $entry/compare/$run/backtest.json --output ./reports
  dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/compare/$run/result.json --actual ./reports/floorkeeper-loan-$run/result.json
done
```

## The strategy

**The idea** is portfolio insurance: in 1987 Black and Jones described how to hold a multiple of the cushion above a floor, so that the floor survives a fall of a given size. Here the floor is the liquidation price of a loan, and a short in the perpetual contract takes the place of selling.

**Market and candles.** The spot market and the perpetual contract of one coin at Binance, in candles of one hour, with the funding rates. A run lasts a year.

**Entry.** In the first hour it buys coin for twice its money, so half of the coin is borrowed. It never buys coin again.

**Position size.** At 00:00, 04:00 and every four hours after that (UTC) it sizes the short from the last close:

```
owed    = value of the coin - equity
floor   = owed / 0.80                 the value of the coin at which the Engine liquidates it
cushion = value of the coin / floor   1.60 when the loan is opened
hedge   = (1.10 - cushion x (1 - 0.50)) / 0.50, not below 0 and not above 1.10
short   = hedge x floor, never more than the coin
```

If both markets then fall by 50%, the coin and the gain on the short are together worth 1.10 floors. With a cushion of 2.20 or more it holds no short. The log shows the numbers behind every order: `check 2025-10-01T02:00Z coin 0.17507 owed 10025.91 cushion 1.6002 short 0 wanted 0.0657: sell 0.066 perp, buy 0 perp, sell 0 coin`.

**Risk rules,** each with an order that shows it:

| Rule | Example (UTC) | File | Field |
|---|---|---|---|
| Buy the coin | 2025-10-01 01:00 | `result.json` | `orders[0]` |
| Open the short | 2025-10-01 02:00 | `result.json` | `orders[1]` |
| The coin fell and the short is more than 1% of the floor too small: enlarge it | 2025-10-11 08:00 | `result.json` | `orders[2]` |
| The coin rose and the short is more than 9% of the floor too large: cut it | 2022-11-22 16:00 | `compare/sol-2022/result.json` | `orders[20]` |
| The short paid more than 0.5% funding in 24 hours: close it | 2022-11-09 04:00 | `compare/sol-2022/result.json` | `orders[6]` |
| and sell coin to repay part of the loan instead | 2022-11-09 04:00 | `compare/sol-2022/result.json` | `orders[7]` |
| Free margin is less than twice what a larger short needs: sell coin | 2021-03-03 16:00 | `compare/btc-2020/result.json` | `orders[79]` |
| Without the guard: the Engine liquidates the coin | 2026-02-03 20:00 | `compare/btc-no-guard/result.json` | `orders[1]` |

**Exit and settings.** The run closes everything at the end of the year. The settings are in the `payload` of `backtest.json`. Only the interest is `amount` of the venue module. After a change of the coin, `start` or `end`, run step 1 again with `--record`, which adds the checksums of the new files. A longer run without that step goes on after the last price, and does not say so.

## A loan opened in every month

Three examples can be picked to look good. So the loan of `backtest.json` is also opened in every month from February 2020 to December 2025, for ten coins, without the guard and with it. Money left is a share of your own 10,000 USDT: at 1.00 you have it all back, below zero the coin no longer covers the loan.

| Group | Runs | Liquidated | Below zero | Mean | Median | Worst tenth | Better off percent |
|---|---|---|---|---|---|---|---|
| BTC | 71 | 25 → 0 | 0 → 0 | 2.38 → 2.27 | 1.67 → 1.43 | 0.23 → 0.47 | 42.3 |
| BTC ETH BNB SOL | 275 | 129 → 4 | 0 → 2 | 5.65 → 5.49 | 0.59 → 1.01 | 0.21 → 0.33 | 46.5 |
| other coins | 412 | 257 → 77 | 35 → 73 | 4.72 → 4.25 | 0.24 → 0.82 | 0.04 → -0.16 | 45.9 |
| all coins | 687 | 386 → 81 | 35 → 75 | 5.09 → 4.75 | 0.25 → 0.89 | 0.11 → -0.04 | 46.1 |
| BTC since 2023 | 36 | 8 → 0 | 0 → 0 | 2.04 → 1.70 | 2.20 → 1.67 | 0.25 → 0.61 | 36.1 |
| BTC ETH BNB SOL since 2023 | 144 | 58 → 0 | 0 → 0 | 1.94 → 1.91 | 1.12 → 1.12 | 0.22 → 0.44 | 45.8 |

A tenth of the loans end at or below the worst tenth. The last column is the share of loans that the guard left with more money; the other 58% of the Bitcoin loans ended with less. The table is `tables/loans-summary.csv`, and every run is a row of `tables/loans.csv`.

**Where it fails.** 81 loans were liquidated with the guard on. 71 of them went in one hour on 10 October 2025, when XRP, DOGE, ADA, LINK, LTC and AVAX fell by 53% to 68% from the last check: more than the 50% the guard was set for. Of the 72 loans that were open in these coins, one survived. All 71 ended below zero, and 60 of them with less than the same loan left without the guard: a guarded loan holds until a lower price, and is sold there. The other ten (4 DOGE, 2 LINK, 2 ETH, 2 BNB) went in hours with a price spike. The Engine takes one market through its hour before the other, so the coin and its hedge do not move together inside that hour. When only the close of every hour counts, none of the 687 guarded loans is liquidated, against 358 without the guard (`tables/loans-close-only-summary.csv`).

**Is it the setting, and is the loan worth it?** The same 71 Bitcoin loans with the guard set for other falls than 50%, and the same 10,000 USDT in bitcoin without a loan:

| Group | Fall | Liquidated | Mean | Median | Worst tenth | File |
|---|---|---|---|---|---|---|
| BTC | 40% | 25 → 0 | 2.38 → 2.42 | 1.67 → 1.33 | 0.23 → 0.41 | `tables/btc-worst-drop-40-summary.csv` |
| BTC | 60% | 25 → 0 | 2.38 → 1.96 | 1.67 → 1.44 | 0.23 → 0.51 | `tables/btc-worst-drop-60-summary.csv` |
| BTC | no loan | 0 | 1.82 | 1.48 | 0.54 | `tables/btc-no-loan-summary.csv` |

Next to the guarded loan, bitcoin without a loan left a little more in the middle and in the worst tenth, and less on average. The guard keeps a loan open; it does not make borrowing safer than not borrowing.

These commands repeat the Bitcoin rows (246 files, 7 MB). For another fall, add `--set strategy.worstDrop=0.40` to the `table` command; for no loan, `--set strategy.openingLtv=0,charge.amount=0`. Then compare with the table of that name.

```sh
entry=examples/community/lidxgoesgiri-floorkeeper-loan
dotnet run --project $entry/Floorkeeper.Tool -- data --config $entry/backtest.json --table --to 2025-12 --symbols BTCUSDT
dotnet run --project $entry/Floorkeeper.Tool -- table --config $entry/backtest.json --to 2025-12 --symbols BTCUSDT --out ./reports/btc.csv
dotnet run --project $entry/Floorkeeper.Tool -- verify --expected $entry/tables/loans.csv --actual ./reports/btc.csv
```

## Assumptions

- **The lender is the Engine's margin account.** It liquidates the coin when the coin is worth less than 1.25 times what is owed: `marginMaint` 0.20 in `instruments.csv`. A real lender sets its own limit. **One account holds the loan and the short,** so a gain on the short counts at once. With a separate lender you would have to move that money before the next check.
- **Interest is 6% a year,** 50 USDT on the first of every month while the loan is open. The venue module `floorkeeper.monthlyCharge` in this folder takes it. **Fees are 0.1%** for the coin and 0.05% for the perpetual contract, and every order is a market order. Price and size steps are those of today for all years.
- **Fills follow the path of every hourly candle** (`barExecution: ohlcPath`). A sale fills halfway between the close and the low of the hour that has just ended, a purchase halfway between the close and the high. An order takes at most a tenth of the hour's volume (`barVolumeShare: 0.10`).

## Limits

- 50% is the first round number above the deepest fall in four hours that BTC, ETH, BNB and SOL had seen on the spot market by the end of 2022: 46%, Solana on 19 May 2021. Their perpetual contracts fell by up to 53%. The `data` command prints both. Loans opened since 2023 had no part in the choice.
- The four coins were grouped after October 2025. By the end of 2022 XRP, ADA, LTC and AVAX would have passed the same test, and all four failed later. The claim of this entry is Bitcoin; the other nine coins show where it breaks.
- The table helped to make the rule: the limit on funding came after Solana loans in it had been liquidated. Without that limit it happens to 14 of the 63 guarded ones, all opened before 2023.
- Coin that was sold is not bought back when the price recovers. Twelve loans grew too large to be sold within a tenth of the last hour's volume. They count at the last price and are marked `open_at_end`.

## Tests

`dotnet test examples/community/lidxgoesgiri-floorkeeper-loan/Floorkeeper.Tests` needs no download. The tests cover the formula, the module, the strategy on made-up prices inside the Engine, the tool, and the figures in the tables above.
