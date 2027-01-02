# Marriage rule

**Not run yet.** This version holds the rule, the controls and the pass marks.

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
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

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

Not run yet. The rules, the controls and the pass marks above were committed first.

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
