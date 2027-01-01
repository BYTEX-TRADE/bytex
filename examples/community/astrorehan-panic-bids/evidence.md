# Panic Bids: evidence

The tests behind the [README](README.md). Nothing here changes the submitted strategy.

## Stress in full

Every line is a full recalculation by `audit.py --stress`.

| | Profit | Sharpe | Deepest fall | From 2025 | Sharpe | Deepest fall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+134.3%** | **2.14** | **6.4%** | **+12.5%** | **1.12** | **5.8%** |
| Fees tripled (0.30%) | +96.7% | 1.58 | 7.3% | +6.9% | 0.63 | 6.1% |
| Fees and slippage tripled (0.30% and 0.45%) | +87.2% | 1.43 | 7.9% | +5.5% | 0.50 | 6.1% |
| Sold one candle later | +118.8% | 1.68 | 10.5% | +10.9% | 0.77 | 6.7% |
| Bids set from a candle that is four hours old | +114.2% | 1.44 | 13.8% | +7.7% | 0.44 | 13.7% |
| Filled only if the price goes 0.5% below the bid | +86.1% | 1.55 | 7.2% | +6.7% | 0.61 | 6.0% |
| Without XRP, the best coin | +114.9% | 2.04 | 5.8% | +9.2% | 0.92 | 5.4% |
| Distance 2.4, 2.7, 3.3 or 3.6 ATR | +114% to +135% | 1.65 to 2.19 | 5.0% to 10.0% | +9% to +19% | 0.88 to 1.33 | 5.0% to 7.5% |
| ATR over 90, 144, 216 or 360 candles | +123% to +138% | 1.85 to 2.20 | 6.4% to 7.3% | +12% to +13% | 1.01 to 1.15 | 5.8% to 6.4% |
| Sold at the close of the candle that filled (audit only) | +109.6% | 1.64 | 6.0% | +4.3% | 0.40 | 6.0% |
| Control: the same candles, bought at their close | +20.3% | 0.38 | 15.5% | +4.2% | 0.55 | 3.4% |
| Sold with an Engine market order | -39.7% | -0.63 | 45.4% | -5.4% | -0.51 | 8.0% |

## Can it really sell at the close?

The last line of the stress table needs an explanation. With four-hour candles the Engine fills a market order at the close *minus half the distance between the close and the
candle's low*. After a panic that is often several percent, far more than selling 800 USDT costs. So the exit is a limit order 1% below the close that is filled at
once or cancelled. The Engine fills it at the close, and the fee includes 0.05% for slippage.

To see what the exit would really have cost, `audit.py --minutes` looks up the one-minute candle after each exit. It exists for 1,158 of the 1,165.

| Sold at | Against the close | Profit | Sharpe | From 2025 |
| --- | ---: | ---: | ---: | ---: |
| The close, with 0.05% slippage (as submitted) | 0 | +134.3% | 2.14 | +12.5% |
| The average price of the next minute | -0.038% | +135.6% | 2.13 | +12.4% |
| The lowest price of the next minute | -0.227% | +117.9% | 1.89 | +11.0% |

The last two lines pay the 0.10% fee and no extra slippage. In 14 of the 1,158 cases that minute ended more than 1% below the close, so there a real limit order could have
missed. The backtest never needs the market order that follows one candle later. I tested it with an exit that always fails: every position was closed one
candle late, but at the poor price of the Engine's market order, and the profit was gone (-0.3%).

## The next twenty coins

**The next twenty coins.** These are places 11 to 30 of the same May 2020 list, with 400 USDT a bid and the same rules. I had seen fifteen of them in earlier
screens. TFUEL, THETA, OMG, ZRX and IOST I had never looked at.

| | Profit | Sharpe | Deepest fall | Trades |
| --- | ---: | ---: | ---: | ---: |
| All twenty | +140.6% | 1.93 | 8.3% | 1,954 |
| All twenty, from 2025 | +15.6% | 1.00 | 8.3% | 287 |
| The five new ones | +25.5% | 1.13 | 3.2% | 427 |
| The five new ones, from 2025 | +1.1% | 0.21 | 2.7% | 50 |

Each of the twenty made money over the whole period, including those delisted since. The five new ones earned almost nothing since 2025.

## Before June 2020

None of my tests of this idea began before June 2020. So, with the entry already published, I ran the same rules once on July 2018 to May 2020, as long a period as the one since 2025.
The coins are again the ten largest USDT markets of the month before, June 2018: BTC, EOS, ETH, BNB, BCC, XRP, ADA, ONT, TRX and LTC.

| | Profit | Sharpe | Deepest fall | Trades | Won | Mean trade |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **July 2018 to May 2020** | **-2.2%** | -0.11 | 11.1% | 312 | 51% | -0.09% |
| 2018, from July | +4.9% | 2.11 | 1.6% | 56 | 52% | +1.10% |
| 2019 | -4.2% | -0.49 | 7.0% | 176 | 53% | -0.30% |
| 2020, to May | -3.0% | -0.44 | 9.8% | 80 | 45% | -0.47% |
| Fees and slippage tripled | -14.7% | -0.72 | 20.4% | 312 | 46% | -0.59% |
| Control: the same candles, bought at their close | -5.5% | -0.57 | 12.3% | 312 | 46% | -0.18% |

**The idea failed this test.** The bids still did better than buying after the fall, but not by enough to pay the costs. Three days lost 20.4% together, 12 March 2020 alone 9.6%,
more than any day in the backtest. Of eight neighbouring settings two made money, the distances of 3.3 and 3.6 ATR. I did not change the rules because of it.
I do not know why it started to work in 2020, and so cannot say what would make it stop. `audit.py --before` repeats this in 15 seconds.

## Other exchanges

Is the profit only a feature of Binance's candles? After publishing the entry I ran the same rules, with the same costs, on Coinbase, OKX and Bitfinex. None of their prices had been
used for this idea. Each exchange got its own ten coins, chosen as in the entry: the largest markets of May 2020 by traded value, without stablecoins.

I named Coinbase as the main test beforehand, because its spot market has another currency and other customers, and wrote down nine marks for it: a Sharpe ratio above 1, a profit from 2025,
a deepest fall below 15%, a profit with tripled costs, with fills only 0.5% below the bid, without the best coin and without the ten best days, with seven of eight neighbouring settings,
and on the coins that are not in the entry, and a better mean trade than the control. **It passed all nine.** These notes were private, like the others.

| | Coinbase (USD) | OKX (USDT) | Bitfinex (USD) |
| --- | ---: | ---: | ---: |
| **Profit, June 2020 to November 2026** | **+118.3%** | **+144.6%** | **+98.5%** |
| Sharpe | 2.07 | 2.28 | 1.74 |
| Deepest fall | 7.5% | 7.8% | 6.2% |
| Trades | 957 | 1,159 | 1,001 |
| Mean trade | +1.54% | +1.56% | +1.23% |
| **From 2025** | **+16.3%** | **+19.1%** | **+18.5%** |
| Sharpe from 2025 | 1.53 | 1.40 | 1.67 |
| Fees and slippage tripled | +79.6% | +97.8% | +58.1% |
| Sold one candle later | +101.5% | +136.5% | +90.1% |
| Filled only if the price goes 0.5% below the bid | +81.4% | +91.5% | +63.2% |
| Bids set from a candle that is four hours old | +87.8% | +115.8% | +85.7% |
| Without the best coin | +101.6% | +123.0% | +78.9% |
| Control: the same candles, bought at their close | +10.8% | +29.8% | +16.2% |
| Only trades of at most 1% of the value traded in that candle | +117.9% | +141.9% | +81.0% |
| Only the coins that are not in the entry | +43.7% | +62.9% | +37.9% |
| Only trades the entry did not make in the same coin and candle | +54.4% | +70.1% | +51.5% |
| Only days on which the entry bought nothing | +13.2% | +23.1% | +19.8% |

The eight distances and ATR lengths of the [stress table](#stress-in-full) made money on each of the three exchanges. With Coinbase's own fees for a small account, 0.40% and 0.60%,
the profit there is +56.3%, with a Sharpe ratio of 1.03.

**These are not three independent confirmations.** The same coins fall at the same moment everywhere, and 57% to 62% of the trades are in a coin and candle in which the entry bought too.
The last two lines are the cleaner evidence, and the last one rests on only 64 to 110 trades. It is also the same six years, so this says nothing about other times.

**September 2017 to June 2018.** Bitfinex's history reaches further back. September 2017 is the first month with ten coins that had a full month of data behind them, and I took the ten largest of August:
BTC, ETH, OMG, IOTA, LTC, XMR, XRP, ETC, DASH and EOS. The same rules made 77.3%, with a Sharpe ratio of 3.49 and 215 trades. But the deepest fall was 15.3%, over my 15% limit, and without the ten best days 15.2% is left.
(My first run had ZEC instead of EOS, a ranking error found in review. It made 72.0%.) Together with the [table above](#before-june-2020): a profit on Bitfinex up to June 2018, a loss on Binance
from July 2018 to May 2020, and a profit on all four exchanges since. I cannot explain the gap in the middle.

After `prepare_data.py`, this downloads the candles from the exchanges' public interfaces in about five minutes and prints every line:

```sh
python examples/community/astrorehan-panic-bids/venues.py
```

Some details. OKX no longer serves the delisted EOS and BSV, so I could not rank them there. Prices are not rounded to each market's tick. Coinbase suspended XRP from January 2021 to July 2023 and dropped OMG in
2023. Bitfinex's BAB is Bitcoin Cash, up to November 2020, and BSV, OMG, XTZ and EOS ended there between 2022 and 2026. Some of its markets went hours without a trade, so a few positions were held
longer than eight hours, 36 at most.
