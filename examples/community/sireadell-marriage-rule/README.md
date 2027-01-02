# Marriage rule

**Result: the entry FAILS, with 1 of 7 pass marks met. From 2021 to November 2026 it lost 38.5 % after costs. Buying and selling on the first day of each
window made +29.3 %, and on the last day +19.6 %. Choosing the day by the 37 % rule was worse than not choosing at all.**

You meet candidates one at a time. After each you must say yes or no, and a no is final. When do you stop looking? The known answer: let the first
37 % go, whoever they are, and then take the first one better than all of those. It finds the very best one 37 times in 100, and no other rule does
better.

Anyone with a coin to sell this month has exactly this problem. A price you let go doesn't come back. So I gave the rule coins.

## Rule

Time is cut in rounds of 90 days. In the first 45 days of a round each of twelve coins must be bought once, with one twelfth of the account. In the last 45
days it must be sold once. For each coin, at the daily close:

1. Buying: watch 17 days (45 / e, rounded up) and do nothing. Then buy at the first close lower than all of those. No such close by day 45, and it is
   bought on that day.
2. Selling: the same with the highest close.

The 37 % answer assumes the candidates come in random order. Prices don't. They wander, so a new low is often followed by a lower one. That is
the weak spot, and the test shows how much it costs.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

A round starts on 1 February 2021 and every 90 days from there, UTC. The test begins inside the round before that one. At its first
change the rule buys all the coins it would be holding by then. At every change, all coins held then
go back to one twelfth each. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | chooses the day to buy and the day to sell by the 37 % rule |
| eager | buys and sells on the first day of each window |
| late | buys and sells on the last day of each window |
| everything | holds all twelve in equal parts, all the time |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the first day.
3. It earns more than the last day.
4. It earns more than the first day in both halves.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The first two controls buy and sell in the same windows without choosing. The rule holds coins for about the same time as they do, so the difference is the
choice of the day and little else.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: watch 37 %, then leap | -38.5 % | +24.9 % | -50.8 % | 71.9 % | +0.06 | 601 | 7,581 |
| control: first day | +29.3 % | +43.2 % | -9.7 % | 71.3 % | +0.36 | 576 | 14,271 |
| control: last day | +19.6 % | +69.8 % | -29.5 % | 60.5 % | +0.30 | 564 | 9,208 |
| control: all twelve | +146.8 % | +273.9 % | -34.0 % | 75.1 % | +0.57 | 215 | 3,282 |
| rule at double cost | -43.2 % | +19.6 % | -52.5 % | 72.5 % | +0.03 | 600 | 14,601 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 6 of 7 marks not met:

- FAIL 1 ends ahead after costs: -38.5 %
- FAIL 2 earns more than the first day: -38.5 % vs +29.3 %
- FAIL 3 earns more than the last day: -38.5 % vs +19.6 %
- FAIL 4 earns more than the first day in both halves: +24.9 % vs +43.2 %; -50.8 % vs -9.7 %
- FAIL 5 better Sharpe than all twelve coins: +0.06 vs +0.57
- PASS 6 smaller deepest fall than all twelve coins: 71.9 % vs 75.1 %
- FAIL 7 still ahead at double cost: -43.2 %

What I take from it:

- The rule needs candidates in random order, and prices don't come that way. It buys right after a new low, when a coin is falling, and sells
  right after a new high, when it is rising.
- It lost to both controls in the whole period, and to the first day in both halves.
- It did miss the best days of the rising coins, and it did not miss the falling ones. The 71.9 % deepest fall is nearly that of holding
  all twelve.
- The maths isn't wrong. It answers how to find the very best candidate, and says nothing of what you pay when you miss.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 2,570.76, which counts dollars only and leaves out the coins still held, `totalCommissions`
7,581.43 and `maxDrawdownPercent` 71.93. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Some entries spread purchases over fixed days, such as #2549. I found none that uses the 37 % rule or any other rule for when to stop looking.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-marriage-rule/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-marriage-rule/strategy -c Release -o ./data/marriage-rule/plugins
python examples/community/sireadell-marriage-rule/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/marriage-rule/plugins backtest --config examples/community/sireadell-marriage-rule/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/marriage-rule/plugins backtest --config examples/community/sireadell-marriage-rule/evidence/run-eager.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/marriage-rule/plugins backtest --config examples/community/sireadell-marriage-rule/evidence/run-late.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/marriage-rule/plugins backtest --config examples/community/sireadell-marriage-rule/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/marriage-rule/plugins backtest --config examples/community/sireadell-marriage-rule/evidence/run-double-cost.json
python examples/community/sireadell-marriage-rule/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
