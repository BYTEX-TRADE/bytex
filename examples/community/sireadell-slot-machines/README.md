# Slot machines

**Not run yet.** This version holds the rule, the controls and the pass marks.

You stand before twelve slot machines and do not know which one pays. Play only the best so far and you may miss a better one. Try them
all and you waste coins. There is a neat answer from 1933, now used to test web pages and medicines: for each machine, draw one random
guess from what you believe about it, and play the best guesses. Machines you know little about get a chance, bad ones fade out by
themselves. It is called Thompson sampling. Here the machines are coins and a pull is one week.

## Rule

Once a week, at the daily close:

1. For each coin, work out the believed weekly payout: the average weekly change so far. A week loses 2.6 % of its weight every week, so
   half is left after about half a year. Four imaginary weeks of zero are added, which keeps early beliefs modest.
2. Work out how unsure that belief is, from the spread of the weeks and how many there are.
3. Draw one normal random number per coin: belief plus draw times unsureness. Hold the three coins with the highest result, a third each.

The random numbers depend only on the seed and the date. The same seed gives the same trades every time.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | plays the three coins with the best random draw from the belief about each |
| rule-b | the rule with other random numbers |
| rule-c | the rule with other random numbers again |
| greedy | plays the three coins with the best belief, never tries anything else |
| lot | plays three coins drawn by lot |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the greedy player.
3. It earns more than the greedy player in both halves.
4. It earns more than picking by lot.
5. It has a better Sharpe than all twelve coins.
6. It ends ahead with all three sets of draws.
7. It is still ahead at double cost.

The greedy control holds the same beliefs without the draw. It shows whether trying things out was worth it. Three seeds are run because
one lucky draw proves nothing, and mark 6 asks all three to end ahead.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#4141, also mine, changes its bets by regret over past choices on one market. I found no entry that samples from a belief to decide what to
try.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-slot-machines/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-slot-machines/strategy -c Release -o ./data/slot-machines/plugins
python examples/community/sireadell-slot-machines/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-rule-b.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-rule-c.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-greedy.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-lot.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/slot-machines/plugins backtest --config examples/community/sireadell-slot-machines/evidence/run-double-cost.json
python examples/community/sireadell-slot-machines/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
