# Lottery ticket

**Not run yet.** This version holds the rule, the controls and the pass marks.

Some coins jump 40 % in a day. People remember it, and they pay too much for the chance that it happens again, the way they overpay
for lottery tickets. In shares this is a known effect: the ones with the biggest single day last month did worse the month after (Bali,
Cakici and Whitelaw, 2011). I wanted to know if it holds for large coins, so this rule refuses to own the tickets.

## Rule

Every 28 days, at the daily close:

1. For each of twelve coins, take its best single day of the last 28 days, close to close.
2. Drop the six coins with the biggest one. Put the same amount in each of the other six.
3. Leave it alone for 28 days. No forecast, no stop: all the money is in coins the whole time, so a falling market hurts.

Example: a coin that gained 1 % on each of 28 days has a best day of 1 %. A coin that did nothing for 27 days and then gained 30 %
has a best day of 30 %. Both rose about 30 %. The rule keeps the first and drops the second.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds the six coins whose best single day was the smallest |
| tickets | holds the other six, the coins that just had a huge day |
| calm | holds the six with the smallest daily swings, up and down alike |
| everything | holds all twelve in equal parts, reset on the same days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the tickets.
3. It earns more than the tickets in both halves.
4. It has a better Sharpe than all twelve coins.
5. It has a better Sharpe than the calmest half.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The calm control matters most. Coins with one huge day also swing more in general, so a win over the tickets alone could just mean that
calm coins did better.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Several entries rotate into coins that rose the most over some weeks (#5965 asks other coins for a second opinion, #7582 holds a fixed
basket). I found none that looks at the single biggest day, or that avoids it.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-lottery-ticket/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-lottery-ticket/strategy -c Release -o ./data/lottery-ticket/plugins
python examples/community/sireadell-lottery-ticket/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/lottery-ticket/plugins backtest --config examples/community/sireadell-lottery-ticket/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/lottery-ticket/plugins backtest --config examples/community/sireadell-lottery-ticket/evidence/run-tickets.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/lottery-ticket/plugins backtest --config examples/community/sireadell-lottery-ticket/evidence/run-calm.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/lottery-ticket/plugins backtest --config examples/community/sireadell-lottery-ticket/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/lottery-ticket/plugins backtest --config examples/community/sireadell-lottery-ticket/evidence/run-double-cost.json
python examples/community/sireadell-lottery-ticket/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
