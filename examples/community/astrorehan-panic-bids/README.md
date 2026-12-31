# Panic Bids

**Keep a low bid resting under ten coins, get filled only when someone has to sell at once, and sell again within eight hours.**

When leveraged positions are liquidated and stop orders fire, the sellers do not look at the price. For a few minutes there are more of them
than buyers. A bid that was already waiting far below the market is paid for being there, and part of the fall is usually undone within hours.

The strategy does not predict such a fall. Every four hours it moves one limit order per coin to three average ranges below the last price, and
most of the time nothing happens. This is not a dip-buying signal: a rule that waits for the fall and then buys misses most of the profit
([control](#stress)). A position was open in 5.8% of all four-hour candles, and on average 1.6% of the ten slots were in use.

| Binance spot, after fees and slippage | June 2020 to November 2026 | To 2024 | From 2025 |
| --- | ---: | ---: | ---: |
| **Profit on 10,000 USDT** (bids stay at 900 USDT, no compounding) | **+151.1%** | +137.1% | **+14.0%** |
| **Sharpe ratio** (365 days) | **2.14** | 2.44 | **1.12** |
| **Deepest fall**, in % of the starting 10,000 | **7.2%** | 7.2% | **6.6%** |
| Closed trades | 1,165 | 992 | 173 |
| Winning trades | 68% | 68% | 65% |
| Mean trade after costs | +1.44% | +1.54% | +0.90% |
| The ten coins bought and held | +478% | | -48% |

I chose the rules on data up to 2024 and opened January 2025 to November 2026 once ([details](#how-the-rules-were-chosen)).

**Read this first.** The profit has shrunk: 14% in the 23 months since 2025, against 137% in the four and a half years before. December 2026, checked last,
lost 2.7%. On the worst days all ten bids fill together. And the result depends on selling near the close of a candle, which I checked on
[one-minute prices](#can-it-really-sell-at-the-close).

## Rules

| | |
| --- | --- |
| Markets | BTC, ETH, BNB, BCH, LINK, XRP, EOS, ADA, LTC and ETC against USDT. These were the ten largest of the 112 USDT markets on Binance spot in May 2020, the month before the test starts, without the stablecoin BUSD. The list never changes. EOS ended in May 2025 |
| Candles | Four hours |
| Entry | At each close, if the coin is not held: one limit buy at `close - 3 x ATR(180)`, valid for one candle. The median fill was 6.4% below the last close |
| Exit | At the close of the candle after the one that filled, so 4 to 8 hours after the purchase |
| Size | 900 USDT per bid, always. Ten bids need 9,000 of the 10,000 USDT, so there is no borrowing |
| Risk | No stop: selling into the panic is what the strategy is paid not to do. The limits are the size (9% of the starting balance per coin) and the time (8 hours) |
| Costs | 0.10% fee to buy as a maker, 0.10% fee and 0.05% slippage to sell |

It is a plain JSON document with built-in nodes and four parameters. Each coin has two bid nodes that take turns, because an
order node skips its turn while its last order is still working.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
python examples/community/astrorehan-panic-bids/prepare_data.py

dotnet run -c Release --project src/Bytex.Cli -- documents validate --document examples/community/astrorehan-panic-bids/strategy.json

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/astrorehan-panic-bids/backtest.json

python examples/community/astrorehan-panic-bids/audit.py
```

Each step takes less than two minutes. The Engine's report needs 900 MB in `artifacts/`, because it lists each of the 140,000 bids that were withdrawn.

| Figure to check | Value |
| --- | ---: |
| Ending balance | 25,109.8979639 USDT |
| Orders | 142,510, none rejected |
| Closed positions | 1,165 (788 winners), none left open |
| Fees and slippage | 2,647.51 USDT |
| Maximum drawdown in the Engine | 5.49% |

The Engine measures the drawdown from the running peak, my tables in % of the starting balance. It also annualizes the Sharpe ratio differently and
prints 1.69.

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. [result.json](result.json) is the Engine's report without the list of orders
and with one equity point a month.

**The audit** rebuilds every trade in Python from the candle files, without the Engine. All 2,330 fills agree in time, coin, side, size and price,
and so does the ending balance. It also prints the tables here and tells you whether your run equals `result.json`.

**The data** is [Binance Vision](https://data.binance.vision/)'s four-hour spot candles, May 2020 to November 2026. `prepare_data.py` checks each file
against Binance's checksum and each coin against the SHA-256 in [manifest.json](manifest.json). The data is under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial
use, so it is downloaded and not part of this entry. Binance has no part in this work.

## Results in detail

| | Profit | Sharpe | Deepest fall | Trades | Won | Mean trade |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2020, from June | +28.3% | 2.83 | 6.6% | 204 | 72% | +1.54% |
| 2021 | +58.6% | 3.38 | 6.7% | 268 | 73% | +2.43% |
| 2022 | +12.1% | 1.68 | 7.2% | 86 | 62% | +1.56% |
| 2023 | +14.6% | 1.81 | 6.8% | 198 | 69% | +0.82% |
| 2024 | +23.5% | 2.28 | 6.3% | 236 | 61% | +1.11% |
| 2025 | +3.8% | 0.51 | 6.6% | 88 | 64% | +0.48% |
| 2026, to November | +10.2% | 2.09 | 2.0% | 85 | 66% | +1.33% |

Every coin made money, over the whole period and since 2025. The 1,165 trades fall on 338 days, and trades of one day move together, so the days are the
better count. Without the ten best days the profit is 101.8%, and since 2025 without the best day it is 10.6%.

**Twenty coins the rules were not chosen for.** These are places 11 to 30 of the same May 2020 list, with 450 USDT a bid. Fifteen of them were in my early
screens up to 2024 and in a check of 20 other coins since 2025, five were new.

| | Profit | Sharpe | Deepest fall | Trades |
| --- | ---: | ---: | ---: | ---: |
| June 2020 to November 2026 | +158.2% | 1.93 | 9.3% | 1,954 |
| From 2025 | +17.5% | 1.00 | 9.3% | 287 |

All 20 made money over the whole period, including those delisted since.

## Stress

Every line is a full recalculation by `audit.py --stress`.

| | Profit | Sharpe | Deepest fall | From 2025 | Sharpe | Deepest fall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+151.1%** | **2.14** | **7.2%** | **+14.0%** | **1.12** | **6.6%** |
| Fees tripled (0.30%) | +108.8% | 1.58 | 8.2% | +7.8% | 0.63 | 6.8% |
| Fees and slippage tripled (0.30% and 0.45%) | +98.1% | 1.43 | 8.9% | +6.2% | 0.50 | 6.9% |
| Sold one candle later | +133.6% | 1.68 | 11.8% | +12.2% | 0.77 | 7.5% |
| Bids set from a candle that is four hours old | +128.5% | 1.44 | 15.5% | +8.7% | 0.44 | 15.4% |
| Filled only if the price goes 0.5% below the bid | +96.9% | 1.55 | 8.1% | +7.5% | 0.61 | 6.7% |
| Without XRP, the best coin | +129.3% | 2.04 | 6.6% | +10.3% | 0.92 | 6.0% |
| Distance 2.4, 2.7, 3.3 or 3.6 ATR | +129% to +152% | 1.65 to 2.19 | 5.7% to 11.3% | +10% to +21% | 0.88 to 1.33 | 5.7% to 8.4% |
| ATR over 90, 144, 216 or 360 candles | +139% to +156% | 1.85 to 2.20 | 7.2% to 8.2% | +13% to +15% | 1.01 to 1.15 | 6.6% to 7.2% |
| Sold at the close of the candle that filled | +123.3% | 1.64 | 6.7% | +4.8% | 0.40 | 6.7% |
| Control: the same candles, bought at their close | +28.1% | 0.47 | 16.9% | +5.5% | 0.64 | 3.7% |
| Sold with an Engine market order | -44.6% | -0.63 | 51.1% | -6.1% | -0.51 | 8.9% |

The control shows where the money comes from: buying after the fall earns little, having the bid there during the fall earns the rest.

### Can it really sell at the close?

The last line above needs an explanation. With four-hour candles the Engine fills a market order at the close *minus half the distance between the close and the
candle's low*. After a panic that is often several percent, far more than selling 900 USDT costs. So the exit is a limit order 1% below the close that is filled at
once or cancelled. The Engine fills it at the close, and I charge 0.05% for slippage.

To see what the exit would really have cost, `audit.py --minutes` looks up the one-minute candle after each exit. It exists for 1,158 of the 1,165.

| Sold at | Against the close | Profit | Sharpe | From 2025 |
| --- | ---: | ---: | ---: | ---: |
| The close, with 0.05% slippage (as submitted) | 0 | +151.1% | 2.14 | +14.0% |
| The average price of the next minute | -0.038% | +152.5% | 2.13 | +13.9% |
| The lowest price of the next minute | -0.227% | +132.6% | 1.89 | +12.4% |

The last two lines pay the 0.10% fee and no extra slippage.

## How the rules were chosen

1. On data up to 2024 I first tried hourly bids on perpetuals (38 versions) and on spot (75), then four-hour bids on spot (63). Buying below the market made money
   in all of them, selling above the market lost. I took round numbers from the middle of the four-hour table, not the best cell.
2. Before opening January 2025 to November 2026 I wrote down ten marks. Among them: a Sharpe ratio above 0.5, a fall below 15%, at least 100 trades, a profit with
   tripled costs, with late exits, with older bids, without the best coin and day, and with at least 8 of 10 neighbouring settings, and no year below -3%.
   **All ten passed.** My research code gave +15.7% there.
3. Afterwards the rules stayed the same. In the Engine a new bid is sent just before the old one is withdrawn, and for that moment both hold cash.
   So I cut the bid from 1,000 to 900 USDT.

I knew one thing about the unopened period: on 10 October 2025 many coins fell by half within an hour. It is the worst day in the
whole test (-6.6%). I did not use it to choose anything, but I cannot claim I had never heard of it.

**December 2026** came last, with everything fixed: **-2.7%** to the 30th, 13 trades, 3 of them winners. It is not in `result.json`, because the monthly files are not published
yet. `audit.py --more` downloads the daily files and prints this figure, the twenty coins and LUNA below.

## When it fails

- **When the fall goes on.** On 10 October 2025 all ten bids filled on the way down and prices went much lower. The five worst days cost 4.1% to 6.6% each.
- **When a coin dies.** Below LUNA in May 2022 the same rules would have lost 409 USDT in three trades. Only the fixed size and the short holding time limit such a loss.
- **When markets are calm or crowded.** With few forced sellers there is nothing to earn, and other people can leave bids too. The mean trade since 2025 is 40% smaller.
- **When the exchange stops.** Candles cannot show an outage. In a real panic an exit can be late, and the stress table shows what one candle costs.
- **With a large account.** 900 USDT is small for these markets. The test assumes that the bids and exits move no price, so I would not scale it without order book data.

This is a historical simulation, not advice.
