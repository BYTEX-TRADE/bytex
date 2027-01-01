# Panic Bids

**Keep a low bid resting under ten coins, get filled only when the price drops suddenly, and sell again within eight hours.**

The idea: when leveraged positions are liquidated and stop orders fire, the sellers do not look at the price, and for a few minutes there are more of
them than buyers. A bid that was already waiting far below the market is paid for being there, and part of the fall is usually undone within hours.
I test this on prices only. The entry does not measure who is selling.

Every four hours the strategy moves one limit order per coin to three average ranges below the last price, and most of the time nothing happens.
It is not a dip-buying signal: a rule that waits for the fall and then buys misses most of the profit ([control](#stress)). A position was open in 5.8% of
all four-hour candles, and on average 1.6% of the ten slots were in use.

| Binance spot, after fees and slippage | June 2020 to November 2026 | To 2024 | From 2025 |
| --- | ---: | ---: | ---: |
| **Profit on 10,000 USDT** (bids stay at 800 USDT, no compounding) | **+134.3%** | +121.8% | **+12.5%** |
| **Sharpe ratio** (365 days) | **2.14** | 2.44 | **1.12** |
| **Deepest fall**, in % of the starting 10,000 | **6.4%** | 6.4% | **5.8%** |
| Closed trades | 1,165 | 992 | 173 |
| Winning trades | 68% | 68% | 65% |
| Mean trade after costs | +1.44% | +1.54% | +0.90% |
| The ten coins bought and held | +478% | | -48% |

**Read this first.** I chose the rules on data up to 2024 and opened January 2025 to November 2026 once ([details](#how-the-rules-were-chosen)). That period was
profitable, but it is short: its t-statistic is 1.5, so luck is not excluded. The profit has also shrunk, and December 2026 lost 2.4%. **On the 23 months before the
backtest, July 2018 to May 2020, the same rules lost 2.2%** ([details](evidence.md#before-june-2020)), so this has not worked at all times. On the other hand, they also made money
on [three other exchanges](evidence.md#other-exchanges) over the same years, so the result is not a peculiarity of Binance's prices. On the worst days most or all of the bids fill together. And the result depends on selling near the close of a candle, which I checked on [one-minute prices](evidence.md#can-it-really-sell-at-the-close).

This page has what you need to understand, run and judge the strategy. [evidence.md](evidence.md) has every further test in full.

## Rules

| | |
| --- | --- |
| Markets | BTC, ETH, BNB, BCH, LINK, XRP, EOS, ADA, LTC and ETC against USDT. These were the ten largest of the 112 USDT markets on Binance spot in May 2020, the month before the test starts, without the stablecoin BUSD. The list never changes. EOS ended in May 2025 |
| Candles | Four hours. Each coin runs its own copy of the document on its own candles |
| Entry | At each close, if the coin is not held: one limit buy at `close - 3 x ATR(180)`, valid for one candle. The price is rounded to the market's tick and the size down to its step. It fills when the price touches it. The median fill was 6.4% below the last close |
| ATR | Wilder's: the plain mean of the first 180 true ranges, then smoothed by 1/180 |
| Exit | At the close of the candle after the one that filled, so 4 to 8 hours after the purchase, with a limit order 1% below that close that is filled at once or cancelled ([why](evidence.md#can-it-really-sell-at-the-close)). The next bid goes out at the same close. If the sale fails, the position is closed with a market order one candle later, and again at every close until it is gone |
| Size | 800 USDT per bid. Ten bids need 8,000 of the 10,000 USDT and there is no borrowing. While a coin's bid is replaced, both the old and the new one hold cash for a moment, so about 8,815 USDT must be free. The account could lose almost 12% before a bid would shrink |
| Risk | No stop loss: selling into the panic is what the strategy is paid not to do. The limits are the size, 8% of the starting balance per coin, and the time |
| Costs | 0.10% fee to buy as a maker, 0.10% fee and 0.05% slippage to sell |

It is a plain JSON document with built-in nodes and four parameters. [strategy.json](strategy.json) trades BTC, and the nine files in [coins](coins) are the same document with another
market's name, which the audit checks. The Engine runs a document on the candles of its first coin, so one shared document could price the other coins from old data. Each document has two bid nodes
that take turns, because an order node skips its turn while its last order is still working.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
python examples/community/astrorehan-panic-bids/prepare_data.py

dotnet run -c Release --project src/Bytex.Cli -- documents validate --document examples/community/astrorehan-panic-bids/strategy.json

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/astrorehan-panic-bids/backtest.json

python examples/community/astrorehan-panic-bids/audit.py
```

Each step takes less than two minutes. The Engine's report needs 900 MB in `artifacts/`, because it lists each of the 137,000 bids that were withdrawn.

| Figure to check | Value |
| --- | ---: |
| Ending balance | 23,430.82064138 USDT |
| Orders | 139,187, none rejected |
| Closed positions | 1,165 (788 winners), none left open |
| Fees and slippage | 2,353.31 USDT |
| Maximum drawdown in the Engine | 4.93% |

The Engine measures the drawdown from the running peak, my tables in % of the starting balance. It also annualizes the Sharpe ratio differently and
prints 1.70. The run uses every candle in the catalog, 1 May 2020 to 30 November 2026. The first 180 candles only fill the ATR. The fees are part of the market definitions
that `prepare_data.py` writes.

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. [result.json](result.json) is the Engine's report with the lists of orders, fills, positions and
account states emptied and one equity point a month. The full lists are in your own report. With the coins and the data in reverse order the Engine gives the same fills.

**The audit** rebuilds every trade in Python from the candle files, without the Engine. All 2,330 fills agree in time, coin, side, size, price and fee,
and so does the ending balance. It also prints the tables here and tells you whether your run equals `result.json`.

**The data** is [Binance Vision](https://data.binance.vision/)'s four-hour spot candles. `prepare_data.py` checks each file
against Binance's checksum and each coin against the SHA-256 in [checksums.txt](checksums.txt). Should Binance change old files, it names the coins and goes on. The data is under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial
use, so it is downloaded and not part of this entry. Binance has no part in this work.

## Year by year

| | Profit | Sharpe | Deepest fall | Trades | Won | Mean trade |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2020, from June | +25.1% | 2.83 | 5.9% | 204 | 72% | +1.54% |
| 2021 | +52.1% | 3.38 | 6.0% | 268 | 73% | +2.43% |
| 2022 | +10.7% | 1.68 | 6.4% | 86 | 62% | +1.56% |
| 2023 | +13.0% | 1.81 | 6.0% | 198 | 69% | +0.82% |
| 2024 | +20.9% | 2.28 | 5.6% | 236 | 61% | +1.11% |
| 2025 | +3.4% | 0.51 | 5.8% | 88 | 64% | +0.48% |
| 2026, to November | +9.1% | 2.09 | 1.8% | 85 | 66% | +1.33% |

Every coin made money, over the whole period and since 2025. The 1,165 trades fall on 338 days, and trades of one day move together, so the days are the
better count. Without the ten best days the profit is 90.5%, and since 2025 without the best day it is 9.4%.

## Stress

Every line is a full recalculation by `audit.py --stress`. [The full table](evidence.md#stress-in-full) is in evidence.md.

| | Profit | Sharpe | Deepest fall | From 2025 | Sharpe | Deepest fall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+134.3%** | **2.14** | **6.4%** | **+12.5%** | **1.12** | **5.8%** |
| Fees and slippage tripled (0.30% and 0.45%) | +87.2% | 1.43 | 7.9% | +5.5% | 0.50 | 6.1% |
| Sold one candle later | +118.8% | 1.68 | 10.5% | +10.9% | 0.77 | 6.7% |
| Filled only if the price goes 0.5% below the bid | +86.1% | 1.55 | 7.2% | +6.7% | 0.61 | 6.0% |
| Without XRP, the best coin | +114.9% | 2.04 | 5.8% | +9.2% | 0.92 | 5.4% |
| Distance 2.4, 2.7, 3.3 or 3.6 ATR | +114% to +135% | 1.65 to 2.19 | 5.0% to 10.0% | +9% to +19% | 0.88 to 1.33 | 5.0% to 7.5% |
| ATR over 90, 144, 216 or 360 candles | +123% to +138% | 1.85 to 2.20 | 6.4% to 7.3% | +12% to +13% | 1.01 to 1.15 | 5.8% to 6.4% |
| Control: the same candles, bought at their close | +20.3% | 0.38 | 15.5% | +4.2% | 0.55 | 3.4% |
| Sold with an Engine market order | -39.7% | -0.63 | 45.4% | -5.4% | -0.51 | 8.0% |

The control shows where the money comes from: buying after the fall earns little, having the bid there during the fall earns the rest.

**The last line needs an explanation.** With four-hour candles the Engine fills a market order at the close *minus half the distance between the close and the
candle's low*, often several percent after a panic. So the exit is a limit order 1% below the close that is filled at once or cancelled. The real one-minute prices after 1,158
of the 1,165 exits averaged 0.038% below the close, and at the *lowest* price of that minute the profit is still +117.9%. In 14 exits a real limit order could have missed. With an exit that always fails,
so that every position is sold one candle late at the price of the Engine's market order, the profit was gone (-0.3%). `audit.py --minutes` looks up these prices ([details](evidence.md#can-it-really-sell-at-the-close)).

## Other years and other exchanges

After publishing the entry I ran the same rules, with the same costs, where I had not tested this idea before. Each time the coins were the ten largest of that exchange just before the start.

| | Profit | Sharpe | Deepest fall | From 2025 |
| --- | ---: | ---: | ---: | ---: |
| **Binance, July 2018 to May 2020** ([details](evidence.md#before-june-2020)) | **-2.2%** | **-0.11** | 11.1% | |
| Coinbase, June 2020 to November 2026 ([details](evidence.md#other-exchanges)) | +118.3% | 2.07 | 7.5% | +16.3% |
| OKX, the same years | +144.6% | 2.28 | 7.8% | +19.1% |
| Bitfinex, the same years | +98.5% | 1.74 | 6.2% | +18.5% |
| Bitfinex, September 2017 to June 2018 | +77.3% | 3.49 | 15.3% | |

**July 2018 to May 2020 went against the idea:** the bids did better than buying after the fall, but not by enough to pay the costs. With tripled costs they lost 14.7%, only two of eight
neighbouring settings made money, and 12 March 2020 alone lost 9.6%, more than any day in the backtest. I do not know why it started to work in 2020, and so cannot say what
would make it stop. I did not change the rules because of it.

**Bitfinex up to June 2018 made money,** but with a fall over my limit of 15%, and without the ten best days 15.2% is left. My first run had ZEC instead of EOS, a ranking error found in review. It made 72.0%.

**The other exchanges support it, but are not independent.** The same coins fall at the same moment everywhere, and 57% to 62% of the trades are in a coin and candle in which the entry bought too.
The remaining trades made +54.4% on Coinbase, +70.1% on OKX and +51.5% on Bitfinex. It is also the same six years. With Coinbase's own fees for a small account, the profit there is +56.3%, with a Sharpe ratio of 1.03.

**On Binance itself,** the [next twenty coins](evidence.md#the-next-twenty-coins) made +140.6%, and +15.6% from 2025, with 400 USDT a bid. I had seen fifteen of them in earlier screens. The five new ones made only +1.1% from 2025.

`audit.py --before` repeats the older years, `audit.py --more` the twenty coins, and `venues.py` downloads and runs the other exchanges in about five minutes.

## How the rules were chosen

**Four of about ninety.** This entry is one of four I kept from about ninety ideas, some tried before it and some after. Most were already rejected on older data.
Eleven, this one included, were run once on January 2025 to November 2026, and I dropped seven of those. So allow for luck: with no skill at all, the best of eleven
would show a Sharpe ratio of about 1.1 over these 23 months. This one shows 1.12, so that period alone proves nothing, and the
[test on 2018 to 2020](evidence.md#before-june-2020) went against it. The [other exchanges](evidence.md#other-exchanges) support it, but over the same years.

1. On data up to 2024 I first tried hourly bids on perpetuals (38 versions) and on spot (75), then four-hour bids on spot (63). Buying below the market made money
   in all of them, selling above the market lost. I took round numbers from the middle of the four-hour table, not the best cell.
2. Before opening January 2025 to November 2026 I wrote down ten marks. Among them: a Sharpe ratio above 0.5, a fall below 15%, at least 100 trades, a profit with
   tripled costs, with late exits, with older bids, without the best coin and day, and with at least 8 of 10 neighbouring settings, and no year below -3%.
   **All ten passed.** My research code gave +15.7% there with 1,000 USDT a bid. These notes were private, so you have only my word for the order of events.
3. Afterwards the signal, distance and holding time stayed the same. I cut the bid from 1,000 to 800 USDT, to have cash to spare, gave each coin its own document and
   added the market order for a failed exit. The last two do not change the trades.

I knew one thing about the unopened period: on 10 October 2025 many coins fell by half within hours. It is the worst day in the
whole test (-5.8%). I did not use it to choose anything, but I cannot claim I had never heard of it.

**December 2026** came after that: **-2.4%** to the 30th, 13 trades, 3 of them winners. It is not in `result.json`, because the monthly files are not published
yet. The [test on 2018 to 2020](evidence.md#before-june-2020) and then the [other exchanges](evidence.md#other-exchanges) came last of all. `audit.py --more` downloads the daily files and prints this figure, the twenty coins and LUNA below.

## When it fails

- **For years at a time.** It did not earn its costs from July 2018 to May 2020 ([table](evidence.md#before-june-2020)).
- **When the fall goes on.** On 10 October 2025 the bids of all nine coins still trading filled on the way down, and prices went much lower. The five worst days cost 3.7% to 5.8% each.
- **When a coin dies.** Under LUNA the same rules would have earned 1,240 USDT up to May 2022, but lost 363 in the last three trades, during its collapse. Only the size and the holding time limit such a loss.
- **When markets are calm or crowded.** Without sudden falls there is nothing to earn, and other people can leave bids too. The mean trade since 2025 is 40% smaller.
- **When the exchange stops.** Candles cannot show an outage. In a real panic an exit can be late, and the stress table shows what one candle costs.
- **With a large account.** 800 USDT is small for these markets. The test assumes that the bids and exits move no price, so I would not scale it without order book data.
- **Live, with the fee taken in the coin.** The sale would then ask for slightly more than the account holds. Pay the fee in another asset, or sell a little less. I have only run backtests.

This is a historical simulation, not advice.
