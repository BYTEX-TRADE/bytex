# Seoul price

**Result: the entry FAILS, with 3 of 7 pass marks met. From 2021 to November 2026 it lost 26.9 % after costs and funding, with a deepest fall of 43.7 %. The
direction was right: before costs the trades made about 21,000 USDT on 100,000, and the opposite bet lost 62.6 %. But the fills cost 40,746 USDT, twice what the
idea earned.**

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

| Run | Return | First half | Second half | Deepest fall | Sharpe | With bitcoin | Fills | Fees, USDT | Funding paid, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| rule: against the Korean crowd | -26.9 % | -33.7 % | +10.2 % | 43.7 % | -0.10 | -0.02 | 2888 | 40,746 | +7,229 |
| control: with the Korean crowd | -62.6 % | -18.9 % | -53.9 % | 72.2 % | -0.54 | +0.02 | 2894 | 35,253 | -5,586 |
| control: without Seoul | -37.9 % | -25.1 % | -17.2 % | 59.3 % | -0.17 | +0.04 | 1443 | 16,508 | +141 |
| rule without funding | -20.2 % | -31.5 % | +16.6 % | 42.8 % | -0.04 | -0.03 | 2889 | 42,246 | +0 |
| rule at double cost | -56.1 % | -48.6 % | -14.5 % | 59.4 % | -0.46 | -0.03 | 2886 | 64,728 | +5,583 |
| BTC future held, no costs | +105.8 % |  |  | 76.7 % | +0.50 |  |  |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365. The last figure is negative when the run was paid more funding than it paid.

The entry fails: 4 of 7 marks not met:

- FAIL 1 ends ahead after costs and funding: -26.9 %
- PASS 2 earns more than its opposite: -26.9 % vs -62.6 %
- PASS 3 better Sharpe than the same sum without Seoul: -0.10 vs -0.17
- FAIL 4 ahead in both halves: -33.7 %; +10.2 %
- FAIL 5 deepest fall under 30 %: 43.7 %
- PASS 6 moves with bitcoin by less than 0.3 either way: -0.02
- FAIL 7 still ahead at double cost: -56.1 %

What I take from it:

- Seoul does say something. Before costs and funding the rule made 21,050 USDT. The same sum without Seoul lost 21,290 and following the crowd lost 32,902. But that is one test
  on twelve coins, and the rule's gain came mostly from 2021 and 2024. In 2022 it lost 17,575.
- It trades far too much for an edge this small: 27 million USDT changed hands over six years, in an account of 100,000. The Korean extra of a coin jumps
  around from week to week, so more than half of the basket changes every Sunday. The price control needed only 11 million.
- At Binance's fee alone, 0.05 % and no slippage, the fills would have cost a third. By that count the rule ends roughly level, and I wouldn't call that a strategy either.
- The short side lost 46,447 before costs and the long side made 67,498. That is what a rising market does to a book like this. It moved independently of bitcoin,
  with a correlation of -0.02.
- It paid 7,229 USDT of funding. The coins it bought paid 20,875, and the shorts got 13,647 of it back.
- CVC's future only opened in November 2020, so the sixty days were full a little late and the first decision came on Sunday 10 January 2021.

`result.json` is the engine's own export of the rule's run, with its two longest lists, `accounts` and `funding`, left empty by `evidence/shorten.py` because the whole file has 31 MB. Its USDT figures are `endingBalance` 71,273.68 (open positions not counted),
`totalCommissions` 40,745.67 and `maxDrawdownPercent` 43.84. The returns above come from the engine's account curve at the end of each day, open positions
at their last price. `score.py` also rebuilds each account from the fills, the candles and the funding record alone, and the two agree.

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
