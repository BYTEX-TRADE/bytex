# Bitcoin Hurdle: rules fixed before any backtest

Most people judge an altcoin by its dollar price. A coin can rise in dollars and still leave its holder with less than if they had simply kept bitcoin. This strategy keeps score in bitcoin: it starts with 1 BTC, holds a coin only while that coin is beating bitcoin, and otherwise waits in BTC.

This file was committed before the first run. No return, chart or backtest of these pairs was looked at while writing it; only traded volume and the number of days listed were. The author does know the broad history of the period, for example that 2021 was strong for altcoins and that LUNA collapsed in 2022.

## Which coins

Every 1 January, the ten coin/BTC pairs on Binance spot with the highest BTC turnover in the December just ended, provided the pair

- has at least 100 daily candles from 1 September to 31 December, so the rule below can be computed, and
- is not a token made to follow a dollar, bitcoin, gold or a staked coin (this removed TUSD, WBTC and PAXG).

Pairs that were later delisted are included. The run starts in 2019, the first year in which ten pairs qualify; 2018 has six.

| Year | Coins, by turnover |
| --- | --- |
| 2019 | ETH, XRP, WAVES, EOS, BNB, TRX, XLM, ADA, LTC, MDA |
| 2020 | MATIC, ETH, BNB, VET, XRP, TOMO, LINK, FET, WAVES, XMR |
| 2021 | ETH, XRP, LTC, BCH, LINK, BNB, ADA, XEM, YFI, ZIL |
| 2022 | ETH, LUNA, MATIC, BNB, SOL, ADA, DOT, SAND, XRP, AVAX |
| 2023 | ETH, BNB, XRP, DOGE, LTC, XMR, SOL, MATIC, ADA, DOT |
| 2024 | ETH, SOL, BNB, AVAX, XRP, ADA, MATIC, LINK, DOGE, XMR |
| 2025 | ETH, XRP, SOL, DOGE, BNB, HBAR, ADA, TRX, LINK, SUI |
| 2026 | ETH, SOL, BNB, XRP, ZEC, SUI, TRX, BCH, AVAX, LINK |

## When to hold a coin

Once a day, at 00:00 UTC, for each coin on the year's list, using its price in BTC:

- **Buy** when the daily close is more than 2% above its 100-day average.
- **Sell** when the daily close is more than 2% below its 100-day average.
- In between, keep doing whatever was being done.

The 2% on either side is the hurdle. It is ten times the 0.2% paid in fees to go in and out, and keeps a coin that hovers at its average from being traded every day.

## Risk rules

- One tenth of the account per coin, measured when it is bought. No borrowing and no short selling.
- A holding is not topped up or trimmed.
- **Crash exit:** every hour, if a held coin is more than 25% below its last daily close, sell it. It can be bought again only at a later daily decision.
- A coin that leaves the list on 1 January is sold.

## How it is tested

- One-hour candles from Binance's public archive, 1 January 2019 to 30 November 2026.
- 0.1% fee on every fill, plus the Engine's own candle-close slippage: a market order fills halfway from the close to that hour's high or low.
- An order may take at most a tenth of an hour's volume. The rest waits for the next hour.
- If a pair stops trading while it is held, the main table counts the holding as **zero**, whatever the last price was.

## What it is compared with

1. **Keeping 1 BTC.** Always worth 1.
2. **The altcoin holder.** The same ten coins, the same sizes, dates and costs, without the rule: bought on 1 January and held until they leave the list.

## What would count as success

- **Main claim:** following the rule leaves more BTC than the altcoin holder has, over the whole period and in at least 6 of the 8 calendar years.
- **Second question, no prediction:** does it also beat keeping 1 BTC?

Both answers are published either way. The main result uses the settings above even if others turn out better. The other settings that will be run, all of them reported: averages of 50 and 200 days, hurdles of 0% and 5%, and a 0.3% fee.
