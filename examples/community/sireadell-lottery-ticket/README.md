# Lottery ticket

**Result: the entry FAILS, with 2 of 7 pass marks met. From 2021 to November 2026 the rule made +43.5 % after costs. The coins it refused
to own, the ones that had just jumped, made +148.8 %. Holding all twelve made +143.0 %.**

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
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The first decision in the test is at the close of 12 January 2021, a Tuesday, and then every 28 days, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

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

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: no lottery tickets | +43.5 % | +104.8 % | -29.9 % | 79.4 % | +0.42 | 617 | 18,273 |
| control: only the tickets | +148.8 % | +386.3 % | -48.8 % | 80.8 % | +0.59 | 638 | 42,984 |
| control: the calmest half | +185.0 % | +163.7 % | +8.1 % | 73.5 % | +0.60 | 487 | 20,517 |
| control: all twelve | +143.0 % | +272.7 % | -34.8 % | 73.7 % | +0.56 | 161 | 2,616 |
| rule at double cost | +32.5 % | +95.0 % | -32.1 % | 79.8 % | +0.40 | 614 | 35,055 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 5 of 7 marks not met:

- PASS 1 ends ahead after costs: +43.5 %
- FAIL 2 earns more than the tickets: +43.5 % vs +148.8 %
- FAIL 3 earns more than the tickets in both halves: +104.8 % vs +386.3 %; -29.9 % vs -48.8 %
- FAIL 4 better Sharpe than all twelve coins: +0.42 vs +0.56
- FAIL 5 better Sharpe than the calmest half: +0.42 vs +0.60
- FAIL 6 smaller deepest fall than all twelve coins: 79.4 % vs 73.7 %
- PASS 7 still ahead at double cost: +32.5 %

What I take from it:

- Over the whole test the guess was wrong. A coin that had just jumped did far better than the rest in 2021 to 2023.
- From 2024 it turned around: the tickets lost 48.8 % and the rule 29.9 %. That is one half of one test, so I build nothing on it.
- Picking calm coins worked better than picking coins without a jackpot day, and the two are not the same thing.
- Every run fell by more than 70 % at some point. This is a full-time holder of coins, not a safe account.
- The choice is made on one fixed day in 28. Another starting day gives other figures, and I did not try any.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 9,225.34, which counts dollars only and leaves out the coins still held, `totalCommissions`
18,273.16 and `maxDrawdownPercent` 79.39. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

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
