# Locked rules

Written on 28 December 2026, before any price after 31 December 2023 was downloaded or looked at.
Nothing below, and no trading code, changes after the final run. Only its results get added.

The stopping rule in this strategy has already failed its control test on 2020 to 2023 prices. This run is a record of what happens next, not an attempt to rescue it.

## Trading rules

1. Binance spot, long only, BTCUSDT and ETHUSDT, 4-hour candles. One account and one tax jar for both.
2. At each candle's close, buy a coin that is not held if the close is above its EMA(200). Sell it if the close is below.
3. Put at most 25% of the account in each coin, measured when buying. Money in the jar and tax already paid do not count as part of the account. This size was chosen for safety, not from results, and no other size was compared.
4. After each winning sale, move 31.2% of the gain to the jar. Fees reduce the gain. Losing sales do not reduce the jar.
5. If the jar is above zero and bigger than the tax year's profit, stop buying until the next tax year. Coins already held are still sold by rule 2.
6. The tax year starts on 1 April at 00:00 India time (31 March, 18:30 UTC). The jar is then paid out, and its count and the year's profit restart from zero.

## Settings

| Setting | Value |
| --- | --- |
| Engine commit | `0cc833dadc17d5e616a2109f1c7f184541184ab8` |
| Prices | Binance monthly 4-hour files, September 2023 to November 2026 |
| Warm-up | September to December 2023, no trading |
| Trading | from the candle closing 1 January 2024, 00:00 UTC, to the one closing 1 December 2026, 00:00 UTC, when everything is sold |
| Starting money | 10,000 USDT, empty jar |
| Fee | 0.12% a side |
| Fills | the engine's default for candles: buys halfway from the close to the high, sells halfway to the low; at most a tenth of a candle's volume |
| Tax | 31.2%, no relief for losses, 1% TDS left out |

`backtest.json` is the run. The comparison is `lab ... final`, which uses the same strategy.

## What it is compared with

Each at the same 25% size, and each shown before and after tax:

- the same trend rule without the jar. "Before tax" for this one is a run with no tax at all
- 200 runs for each coin (400 in all) with Tax Jar's pauses moved to random dates, on that coin's own account. Seed 20231231 for BTC and 20231232 for ETH. The method is in `trials/TRIALS.md`
- buying at the start and holding to the end

## Pass marks

"Worst fall" is the biggest drop from a peak in money after tax, checked at every 4-hour candle.

There are three separate accounts, each starting with 10,000 USDT and its own empty jar:

- **BTC and ETH:** trades both coins from one account with one jar. Marks 3, 4 and 5 use this account.
- **BTC alone** and **ETH alone:** each trades only that coin, still with at most 25% of its account in it. Marks 1 and 2 use these two, because a shared account has only one worst fall. Both coins must pass.

"Middle" is the median: halfway between the 100th and 101st of the 200 worst falls.

1. Smaller worst fall than the plain trend rule, on BTC alone and on ETH alone.
2. Smaller worst fall than the middle random-pause run, on BTC alone and on ETH alone. A tie fails, so no pauses means a fail.
3. Worst fall under 25% for the BTC and ETH account.
4. The BTC and ETH account ends with more money after tax than it started with.
5. Two runs of `backtest.json` give the same `result.json`, apart from the clock times `runStarted`, `runFinished` and `elapsedSeconds`.

Every mark is reported, passed or failed. A final run that passes does not cancel the failed control test.
