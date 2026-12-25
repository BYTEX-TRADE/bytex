# Rules, fixed before the evidence runs

Written on 25 December 2026, before the runs under "Evidence" in the README were made. The daily prototype and a handful
of engine runs (used to choose how orders are filled and to find a bug in unfinished exits) had been seen by then,
including years after 2022. So 2023 to 2026 is a second period, not an untouched one. December 2026 had not been downloaded.

## Strategy

| Rule | Value | Why |
| --- | --- | --- |
| Market | Every Binance USD-M perpetual quoted in USDT whose underlying is a coin, including the delisted | No hand-picked list |
| Universe | The 40 with the highest average daily volume over 90 days, all 90 traded | Liquid enough to trade, old enough to measure |
| Score | 7-day average of aggressive buying as a share of volume | One week of flow, one week of holding |
| Portfolio | Long the top 8, short the bottom 8, equal money, 1x equity in total | Neutral to the market's direction |
| Rebalance | Monday, from data up to 00:00 UTC, orders at 01:00:01 UTC | The first day of the week, and an hour to act |
| Cash rule | Fewer than 24 coins to rank: hold nothing | A ranking of a handful of coins means nothing |

## Risk

| Rule | Value |
| --- | --- |
| Position size | 6.25% of equity, never more than 0.1% of the coin's average daily volume |
| Runaway position | Past twice its intended size it is cut back to it, checked daily |
| Halted or delisted coin | Closed the day after it stops trading |
| Brake | 20% below the equity peak on a Monday: half size, until the loss is under 10% |
| Stop | 40% below the equity peak: close everything, for good |

## Cost

Orders fill at the first price traded after they are sent. Each trade pays 0.15%: Binance's 0.05% taker fee and 0.10% for
slippage. The engine's own slippage rule applied to one-minute candles gave 0.078% on 699 of these trades. An order takes at
most 10% of an hour's volume.

## What will be reported, whatever it shows

The other six weekdays; the scores shuffled between coins; flow a day older; neighbouring settings; costs up to 0.50%; each
side alone; the engine's plain market orders on hourly candles; market exposure and alpha; December 2026.
