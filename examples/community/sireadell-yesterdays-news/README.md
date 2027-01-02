# Yesterday's news

**Not run yet.** This version holds the rule, the controls and the pass marks.

When everybody talks about a coin, most people who wanted it have already bought it. When nobody talks about it, its price may hold no
excitement at all. So this rule holds the coins people have stopped looking at.

I measure attention with money and not with words: the coin's part of all the USDT traded in the twelve coins. If the whole market gets
busier, nobody's part changes. If one coin takes the stage, the others lose their part without doing anything.

## Rule

Every 28 days, at the daily close:

1. For each coin, take its part of the day's trading, averaged over the last 28 days. That is now.
2. Take the same over the 180 days before. That is its habit.
3. Divide now by habit. Hold the six coins with the lowest result in equal parts, for 28 days.

All the money is in coins all the time. There is no stop.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds the six coins whose part of all trading fell the most against their habit |
| crowded | holds the other six, which gained attention |
| losers | holds the six with the worst price change over the same 28 days |
| everything | holds all twelve in equal parts, reset on the same days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the crowded half.
3. It earns more than the crowded half in both halves.
4. It has a better Sharpe than all twelve coins.
5. It earns more than the losers.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

Coins lose attention when they fall, or when they do nothing. The losers control picks by price alone over the same days, so it shows
whether attention says anything that price does not.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Many entries wait for volume to spike or dry up in one market (#2193 waits for a quiet spell and then a thrust). I found none that
compares a coin's part of all trading with its own habit to choose between coins.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-yesterdays-news/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-yesterdays-news/strategy -c Release -o ./data/yesterdays-news/plugins
python examples/community/sireadell-yesterdays-news/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-crowded.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-losers.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-double-cost.json
python examples/community/sireadell-yesterdays-news/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
