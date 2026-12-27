# Liquidation Guard

People who buy with borrowed money can lose everything in a single crash, even when the coin later recovers, because the exchange closes the whole position at the worst moment. Liquidation Guard sells a part of the position each time that moment gets too near, so that what is left can survive.

The rules, the comparisons and what would count as success were written down in [RULES.md](RULES.md) and [pushed](https://github.com/EcstaceeLOR/bytex/commit/6ac1bfcbd7b6e21c033d2a6cee6137be8e783a44) before any backtest was run.

## Result

**It met its target. Of 231 trades at 3x, the exchange closed 71 without the guard and 2 with it.**

![Trades liquidated and average money left](chart.svg)

Each trade starts with 10,000 USDT on the 1st of a month and lasts 90 days.

| 231 trades on BTC, ETH and SOL | Liquidated | Average left (USDT) | Middle trade (USDT) |
| --- | --- | --- | --- |
| **Liquidation Guard, 3x** | **2** | **14,768** | **10,507** |
| Doing nothing, 3x | 71 | 16,396 | 10,765 |
| Plain stop, 3x | 1 | 12,121 | 9,450 |
| No borrowing, 1x | 0 | 12,765 | 10,508 |

- **Main claim: met.** The guard had to be liquidated in at most a quarter as many trades as doing nothing (2 against 71) and leave at least as much on average as the plain stop (14,768 against 12,121).
- **What the protection cost:** 10% of the average, and 2% of the middle trade, against doing nothing. Four fifths of the gap in the average comes from SOL, where doing nothing kept more of a few very large rises.

**The long run was wiped out in its first trade.** `backtest.json` is one BTC account from February 2020 to November 2026, a start chosen in advance. On 12 March 2020 BTC fell 29% inside one hour, from 7,358 to 5,199 USDT. The guard had already sold 44% of the position, but it acts only when an hour ends, and the exchange was faster.

| BTC, February 2020 to November 2026 | Left from 10,000 USDT |
| --- | --- |
| Liquidation Guard, 3x | 0, liquidated on 12 March 2020 |
| Doing nothing, 3x | 0, liquidated on 12 March 2020 |
| Plain stop, 3x | 854 |
| No borrowing, 1x | 24,766 |

## What it shows

- **The guard turns most liquidations into smaller losses.** In the 71 trades that were liquidated without it, it left 4,858 USDT on average instead of 28. By coin, with the guard and without it: BTC 2 and 12, ETH 0 and 25, SOL 0 and 34, out of 80, 80 and 71 trades.
- **It prevents wipe-outs, not big losses.** 70 of the 231 guarded trades still ended with less than half their money. That is 82 when doing nothing, 41 with the plain stop and 8 without borrowing.
- **It does not make borrowing safe.** Both failures were BTC trades open in March 2020. A crash that fits inside one hour gets past it.
- **Not borrowing did as well in the middle trade** (10,508 against 10,507) and was never liquidated. What the guard adds over it is a larger share of the big rises.
- **Repeating a 3x trade for years was a bad idea with every method.** The long run without borrowing ended far ahead of the other three.

Use it if you have decided to borrow anyway. It is not a reason to start.

## The rules

| | |
| --- | --- |
| Market | Binance USDT perpetuals: BTC, ETH and SOL |
| Candles | One hour, plus the funding rates that were really charged |
| Entry | Buy at three times the account. The whole account is the margin |
| Distance | How far the price would have to fall, in percent, before the exchange closes the position |
| Normal day | The average gap between a day's high and low, in percent, over the last 20 full days |
| Guard | At the end of every hour, if the distance is less than four normal days, sell a quarter of what is left. Never buy back during a trade |
| Exit | After 90 days |
| Costs | 0.05% per fill. A market order at a candle's close fills halfway to that hour's high or low. An order takes at most a tenth of an hour's volume |
| Liquidation | When the account is worth less than 1% of the position, checked at the open, high, low and close of every hour |

RULES.md leaves a few practical points open. They were settled before the first run:

- A day's gap is measured as a percentage of its close, and only days with all 24 candles count.
- In a violent hour the Engine can close a position so late that the account owes money. Exchanges do not collect that debt, so it counts as zero. This applies to every method.
- In the long run, the next trade opens an hour after the last one closes.

## Other settings

These were named in RULES.md before the first run. All of them are here.

| Setting changed | Liquidated | Average left (USDT) | Middle trade (USDT) |
| --- | --- | --- | --- |
| None (the submitted rules) | 2 | 14,768 | 10,507 |
| Act at three normal days | 13 | 15,648 | 10,694 |
| Act at five normal days | 2 | 14,078 | 10,402 |
| Sell a tenth each time | 4 | 15,196 | 10,441 |
| Sell half each time | 2 | 14,492 | 10,350 |

| Starting size | Guard: liquidated | Guard: average left | Guard: middle | Nothing: liquidated | Nothing: average left | Nothing: middle |
| --- | --- | --- | --- | --- | --- | --- |
| 2x | 2 | 14,315 | 11,000 | 29 | 15,190 | 11,000 |
| 5x | 6 | 15,254 | 10,009 | 123 | 20,138 | 333 |
| 10x | 7 | 15,128 | 9,652 | 175 | 24,999 | 379 |

Every setting cut liquidations by more than three quarters. The table also shows why averages mislead with borrowed money: at 10x, doing nothing has the highest average of all, yet the exchange closed 175 of the 231 trades and the middle trade kept 379 of its 10,000 USDT. A few huge winners make up the difference.

## Reproduce it

You need the .NET 10 SDK and Python 3.9 or later. Run everything from the repository root. On Windows, use `python` for `python3`.

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/ecstaceelor-liquidation-guard -c Release

# Download the candles and funding rates, check them against Binance's published checksums and fill the catalog (480 files)
python3 examples/community/ecstaceelor-liquidation-guard/prepare_data.py data/liquidation-guard src/Bytex.Cli/bin/Release/net10.0/bytex examples/community/ecstaceelor-liquidation-guard/bin/Release/net10.0/LiquidationGuard

# The long run: this gives result.json
dotnet run --no-build -c Release --project src/Bytex.Cli -- --plugins examples/community/ecstaceelor-liquidation-guard/bin/Release/net10.0 --log-level Error backtest --config examples/community/ecstaceelor-liquidation-guard/backtest.json

# The 231 trades with each of the four methods (924 runs, about 10 minutes)
dotnet run --no-build -c Release --project src/Bytex.Cli -- --plugins examples/community/ecstaceelor-liquidation-guard/bin/Release/net10.0 --log-level Error backtest --config examples/community/ecstaceelor-liquidation-guard/trades-btc-eth.json
dotnet run --no-build -c Release --project src/Bytex.Cli -- --plugins examples/community/ecstaceelor-liquidation-guard/bin/Release/net10.0 --log-level Error backtest --config examples/community/ecstaceelor-liquidation-guard/trades-sol.json

# Work out every trade a second time, compare, and print the figures above
python3 examples/community/ecstaceelor-liquidation-guard/check.py data/liquidation-guard examples/community/ecstaceelor-liquidation-guard/trades-btc-eth.json examples/community/ecstaceelor-liquidation-guard/trades-sol.json
```

`long-run-others.json` and the two `other-settings` files run the same way. [trades.csv](trades.csv) lists all 924 trades, so the main table can be checked without running anything.

Figures to look for in `result.json`, all in USDT:

| Field | Value |
| --- | --- |
| `totalOrders`, number of `fills`, `totalPositions` | 4, 4, 1 |
| `liquidations` | one, of 1.803 BTC at 5,199.17 |
| `totalPnl` | -11,108.11759499 from 10,000, counted above as 0 left |
| `totalCommissions` | 25.36922951 |

- **Engine:** 1.0.1, commit `0cc833d`. No seed is used, and a second run gave the same result.
- **Data:** hourly candles and funding rates from [Binance's public archive](https://data.binance.vision), January 2020 to November 2026. No account is needed, and no market data is included here. `prepare_data.py` prints a checksum over every archive file it used: `29304477c5dde29be52e429ac6a03384ac0264a99f540771bdb42a305a2174a9`.

## How it was checked

`check.py` shares no code with the strategy or the Engine. From the candles and funding rates alone it simulates the exchange, the fees, the liquidations and the rules, then compares the money left and the number of liquidations with the Engine's own result. All 924 trades in the main table and the four long runs agree to within 0.01 USDT, and so do the 2,310 runs for the other settings. When given one wrong setting at a time (4.1 normal days, a 19-day average, a 0.051% fee, a 1.1% margin rate), it reported differences.

This comparison found one mistake, which was fixed. If a trade had already been closed early, the strategy opened a new one at the very last moment of the test and paid fees for it. That made the plain stop look 60 USDT worse on average than it is. The guard's results did not change.

## Limits

- The 231 trades overlap in time and the three coins often fall together, so this is far fewer than 231 independent tests.
- The period starts in 2020 and prices mostly rose. In a long slow fall the guard keeps selling at lower prices.
- The author knew the broad history of these markets, including the big crashes, when choosing the rules.
- The Engine charges no extra fee for a liquidation and uses one margin rate for every size. Real exchanges differ, so read your own exchange's rules.
- Binance's monthly files have no SOL candles for 26 to 28 February 2022 and 1 to 2 April 2022. Nothing can happen on those days in the test, and the SOL trade of March 2022 starts three days late because of it.
- It has only been run as a backtest. It does not load past candles by itself, so a live run would wait 20 days before its first trade.
