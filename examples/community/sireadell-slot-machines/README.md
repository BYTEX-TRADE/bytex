# Slot machines

**Result: the entry FAILS, with 2 of 7 pass marks met. From 2021 to November 2026 it made +10.8 % after costs. Two other sets of random draws
made -81.3 % and +40.3 %, so the result is mostly luck. The same beliefs without any draw made +407.4 %.**

You stand before twelve slot machines and do not know which one pays. Play only the best so far and you may miss a better one. Try them
all and you waste coins. There is a neat answer from 1933, now used to test web pages and medicines: for each machine, draw one random
guess from what you believe about it, and play the best guesses. Machines you know little about get a chance, bad ones fade out by
themselves. It is called Thompson sampling. Here the machines are coins and a pull is one week.

## Rule

Once a week, at the daily close:

1. For each coin, work out the believed weekly payout: the average weekly change so far, in logarithms. A week loses 2.6 % of its weight every week, so
   half is left after about half a year. Four imaginary weeks of zero are added, which keeps early beliefs modest.
2. Work out how unsure that belief is, from the spread of the weeks and how many there are.
3. Draw one normal random number per coin: belief plus draw times unsureness. Hold the three coins with the highest result, a third each.

The random numbers depend only on the seed and the date. The same seed gives the same trades every time.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The weekly decision is taken at the close of Tuesday, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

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

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: Thompson sampling | +10.8 % | +183.6 % | -60.9 % | 88.8 % | +0.38 | 2250 | 204,199 |
| rule, second set of draws | -81.3 % | -56.3 % | -57.3 % | 93.0 % | -0.06 | 2213 | 41,868 |
| rule, third set of draws | +40.3 % | +166.3 % | -47.3 % | 82.2 % | +0.44 | 2179 | 184,252 |
| control: no draw | +407.4 % | +482.0 % | -12.8 % | 72.4 % | +0.73 | 501 | 66,142 |
| control: by lot | -34.9 % | +172.7 % | -76.1 % | 94.2 % | +0.24 | 2474 | 215,029 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | -45.7 % | +100.1 % | -72.9 % | 94.3 % | +0.21 | 2252 | 310,164 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 5 of 7 marks not met:

- PASS 1 ends ahead after costs: +10.8 %
- FAIL 2 earns more than the greedy player: +10.8 % vs +407.4 %
- FAIL 3 earns more than the greedy player in both halves: +183.6 % vs +482.0 %; -60.9 % vs -12.8 %
- PASS 4 earns more than picking by lot: +10.8 % vs -34.9 %
- FAIL 5 better Sharpe than all twelve coins: +0.38 vs +0.59
- FAIL 6 ends ahead with all three sets of draws: +10.8 %, -81.3 %, +40.3 %
- FAIL 7 still ahead at double cost: -45.7 %

What I take from it:

- Trying things out was expensive. A week is a very noisy pull, so the belief about each coin stays unsure for years and the draw keeps
  sending money to poor coins. It behaves much like picking by lot.
- It trades a lot: about 2,200 fills and a fee bill larger than the starting account. At double cost it loses 45.7 %.
- The method is made for many cheap pulls. Six years of weeks are few pulls, and each one costs money.
- The greedy control looks great, but it is a control. I did not plan it as the strategy, and its second half lost 12.8 %. Choosing it now
  would be choosing after seeing the answer.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 2,085.69, which counts dollars only and leaves out the coins still held, `totalCommissions`
204,198.57 and `maxDrawdownPercent` 88.83. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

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
