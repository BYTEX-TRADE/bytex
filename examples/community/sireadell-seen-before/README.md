# Seen before

**Result: the entry FAILS, with 3 of 7 pass marks met. From 2021 to November 2026 it made +204.3 % after costs, while holding the four coins made
+483.7 %. Asking the 20 least similar cases of the past did better than asking the 20 most similar, +259.5 %. Likeness told it nothing useful.**

"This chart looks just like last spring." People who trade say it every week, and they usually remember the one case that suits them. A computer
can look at all of them. Weather forecasters did this before they had models: find the days in the archive most like today, and see what the weather
did next (Lorenz, 1969).

This rule does it with coins. It has no opinion on what a good chart is. Only the past has one.

## Rule

Once a week, at the daily close, for each of four coins:

1. Take its last four weekly changes and divide them by their typical size. What is left is a shape.
2. Compare it with every earlier four weeks of all four coins, in steps of a week, whose following week is already over.
3. Take the 20 most similar. What did they do in the following week on average, in units of their own size? Above zero: hold the coin with a quarter of
   the account. Otherwise that quarter stays in dollars.

At the start of the test there are about 190 earlier cases to choose from, and at the end about 1,400.

## Test, fixed before the first run

Binance spot, daily candles, for BTC, ETH, BNB and XRP. They had the most USDT volume in the 92 days before 1 January 2020
(the first four rows of `evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked.
2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The weekly decision is taken at the close of Tuesday, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | asks the 20 earlier cases that look most like now |
| unlike | asks the 20 cases that look least like now |
| any | asks all earlier cases, whatever they look like |
| everything | holds all four in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the least similar.
3. It earns more than the least similar in both halves.
4. It earns more than the whole past.
5. It has a better Sharpe than all four coins.
6. It has a smaller deepest fall than all four coins.
7. It is still ahead at double cost.

The control that asks the whole past uses the same cases without looking at shapes. If the rule can't beat it, the likeness means nothing.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: the most similar | +204.3 % | +131.6 % | +31.4 % | 64.9 % | +0.62 | 652 | 59,632 |
| control: the least similar | +259.5 % | +262.6 % | -0.9 % | 59.2 % | +0.69 | 613 | 69,268 |
| control: the whole past | +483.7 % | +277.1 % | +54.8 % | 72.6 % | +0.78 | 248 | 5,032 |
| control: all four | +483.7 % | +277.1 % | +54.8 % | 72.6 % | +0.78 | 248 | 5,032 |
| rule at double cost | +150.8 % | +112.0 % | +18.3 % | 66.3 % | +0.56 | 652 | 107,330 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 4 of 7 marks not met:

- PASS 1 ends ahead after costs: +204.3 %
- FAIL 2 earns more than the least similar: +204.3 % vs +259.5 %
- FAIL 3 earns more than the least similar in both halves: +131.6 % vs +262.6 %; +31.4 % vs -0.9 %
- FAIL 4 earns more than the whole past: +204.3 % vs +483.7 %
- FAIL 5 better Sharpe than all four coins: +0.62 vs +0.78
- PASS 6 smaller deepest fall than all four coins: 64.9 % vs 72.6 %
- PASS 7 still ahead at double cost: +150.8 %

What I take from it:

- If the past repeated itself in these shapes, the most similar cases had to beat the least similar ones. They did not.
- The control that asks the whole past has the same figures as holding all four coins. Over every week of the test the average of all earlier cases was above
  zero, so it never sold. In coins that rose this much, "what usually comes next" is simply "up".
- Anything that steps aside had to be right often to make up for the time out, and for 59,632 USDT in fees.
- Four weekly changes are a rough picture of a chart. A finer one would have more ways to look alike by accident, so I wouldn't expect it to do better.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 228,608.57, which counts dollars only and leaves out the coins still held, `totalCommissions`
59,632.45 and `maxDrawdownPercent` 64.93. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries look for one fixed pattern, such as a squeeze or a retest. I found none that has no pattern of its own and searches the past for the
closest cases.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-seen-before/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-seen-before/strategy -c Release -o ./data/seen-before/plugins
python examples/community/sireadell-seen-before/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seen-before/plugins backtest --config examples/community/sireadell-seen-before/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seen-before/plugins backtest --config examples/community/sireadell-seen-before/evidence/run-unlike.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seen-before/plugins backtest --config examples/community/sireadell-seen-before/evidence/run-any.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seen-before/plugins backtest --config examples/community/sireadell-seen-before/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/seen-before/plugins backtest --config examples/community/sireadell-seen-before/evidence/run-double-cost.json
python examples/community/sireadell-seen-before/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
