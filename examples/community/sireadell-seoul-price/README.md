# Seoul price

Koreans mostly buy coins on Korean exchanges, for won, and little money can cross the border to even the prices out. When a coin gets
popular there, it costs more in Seoul than in the rest of the world. This is known as the kimchi premium, and people usually watch it for
bitcoin. I look at it coin by coin, and bet that a coin Seoul suddenly overpays for has been bought by people in a hurry, and will lag.

## Rule

Every Sunday at midnight UTC, 9:00 on Monday morning in Seoul:

1. Divide each coin's price on Upbit by bitcoin's price on Upbit. Do the same on Binance. The won drops out, so no exchange rate is needed.
2. The difference between the two, as a logarithm, is what Seoul pays extra for that coin.
3. Take the average of the last 7 days less the average of the last 60. Some coins always cost more in Seoul, and that is no news.
4. Rank the twelve coins by it. Sell short the four highest and buy the four lowest, one eighth of the account in each. So there
   are as many dollars short as long.

All trades are in Binance's perpetual futures. Upbit is only read, and nothing is ever traded there.

## Test, fixed before the first run

The twelve coins are the ones with the most won traded on Upbit in December 2020, bitcoin aside (`evidence/ranking-2020-12.csv`): XRP, ETH, BCH,
XLM, ADA, CVC, TRX, LINK, ETC, THETA, DOT and QTUM. The list holds only coins that both exchanges still offer today, because I can't get
Upbit's prices of coins it dropped. That flatters the buying side a little, and the selling side not at all.

The test runs from 1 January 2021 to 30 November 2026, with 100,000 USDT. Each fill costs 0.15 %: 0.05 % is Binance's fee for futures and the rest is for
slippage. Funding is charged from Binance's own record. The rule sees finished days only and its orders fill at the next open.

The Binance candles cover 8 hours because funding is paid every 8 hours. A position opened at midnight is then there for the payment at 08:00.
A payment is stamped one second after the hour, so that the candle ending at that moment is in first. `result.json` stamps a fill with
the end of its candle, 08:00.

The parts are parts of 98 % of the account. Changes below 2 % of the account are left out, unless a position is closed entirely. If a candle is missing
on a Sunday, the decision waits for the next day that has them all.

Before the first run I checked the dates in the files, not the prices. Binance's monthly files miss XRP, XLM and TRX from 26 to 28 February 2022 and on 1 and 2
April 2022, and CVC for half a day on 16 May 2025. So one decision moves from Sunday 27 February to the next full day. From that day in May 2025 CVC pays funding every 4
hours, and the payment at 04:00 after a decision still goes to the old position.

| Run | What it does |
| --- | --- |
| rule | sells what Seoul overpays for, buys what it neglects |
| follow | the same coins the other way round |
| price | the same sum and the same trades, but on Binance's prices alone: it sells what rose most against bitcoin and buys what fell most |
| no-funding | the rule without funding payments, to show what they did |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs and funding.
2. It earns more than its opposite.
3. It has a better Sharpe than the same sum without Seoul.
4. It is ahead in both halves, 2021 to 2023 and 2024 to November 2026.
5. Its deepest fall stays under 30 %.
6. Its daily changes have a correlation with bitcoin's of less than 0.3, either way.
7. It is still ahead at double cost.

The price control is the one to beat. A coin that Seoul chases has often just gone up everywhere, so without this control a plain bet against last week's winners
could pass for a Korean effect.

I had not looked at Upbit's prices before writing this. I have used Binance's daily prices of several of these coins in other entries.

## Results

Not run yet.

## Nearest entries

#2102 also holds a basket of perpetuals with equal dollars long and short, ranked by funding. #5431 trades the gap in funding between Binance and OKX.
I found no entry that uses Korean prices.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-seoul-price/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-seoul-price/strategy -c Release -o ./data/seoul-price/plugins
dotnet build examples/community/sireadell-seoul-price/tool -c Release
python examples/community/sireadell-seoul-price/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seoul-price/plugins backtest --config examples/community/sireadell-seoul-price/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seoul-price/plugins backtest --config examples/community/sireadell-seoul-price/evidence/run-follow.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seoul-price/plugins backtest --config examples/community/sireadell-seoul-price/evidence/run-price.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seoul-price/plugins backtest --config examples/community/sireadell-seoul-price/evidence/run-no-funding.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seoul-price/plugins backtest --config examples/community/sireadell-seoul-price/evidence/run-double-cost.json
python examples/community/sireadell-seoul-price/evidence/score.py
```

`prepare.py` checks each Binance file against the SHA-256 Binance publishes. Upbit publishes none, so there the check is that the finished tables
match `evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
