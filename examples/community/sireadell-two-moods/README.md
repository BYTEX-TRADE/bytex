# Two moods

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 it made +269.1 % after costs, more than the plain 20 day rule with
+131.2 %, but holding the four coins made +483.7 % with a better Sharpe. Since 2024 the rule lost 16.2 % and its opposite made +59.7 %.**

Suppose the market has two moods, a calm one and a wild one. Nobody can see which one it is in. But calm moods make small days and wild moods make large ones,
and moods last. From a row of days you can work out how likely each mood is, and even what the moods are like, without being told
either. Hamilton (1989) did this for booms and recessions.

Many rules here ask how wild the last days were. This one asks which mood made them. One large day in a quiet month need not mean
anything.

## Rule

Once a week, at the daily close:

1. Take the last 300 daily changes of four coins held in equal parts.
2. Learn two moods from them, each with its own average, its own swing and its own chance of lasting another day. The learning is the method of Baum and
   Welch, 60 rounds from the same start each time.
3. Work out how likely the calm mood is today. More than one half: hold the four coins in equal parts. Otherwise hold dollars.

Calm is the mood that swings less. Whether it is also the one that earns more is what the test is for.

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
| rule | holds all four while the calm mood is more likely than not |
| plain | holds all four while the last 20 days swung less than the last 300 |
| opposite | holds all four while the wild mood is more likely |
| everything | holds all four in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than its opposite.
3. It earns more than its opposite in both halves.
4. It earns more than the plain 20 days.
5. It has a better Sharpe than all four coins.
6. It has a smaller deepest fall than all four coins.
7. It is still ahead at double cost.

The plain control is the one to beat. It compares the swings of the last 20 days with those of the last 300, which needs one line of code and no model.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: probably calm | +269.1 % | +340.3 % | -16.2 % | 62.0 % | +0.68 | 376 | 46,590 |
| control: last 20 days calm | +131.2 % | +43.2 % | +61.5 % | 70.1 % | +0.54 | 350 | 18,966 |
| control: probably wild | +27.7 % | -20.0 % | +59.7 % | 72.0 % | +0.30 | 314 | 11,689 |
| control: all four | +483.7 % | +277.1 % | +54.8 % | 72.6 % | +0.78 | 248 | 5,032 |
| rule at double cost | +236.0 % | +329.9 % | -21.8 % | 62.2 % | +0.65 | 378 | 88,752 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +269.1 %
- PASS 2 earns more than its opposite: +269.1 % vs +27.7 %
- FAIL 3 earns more than its opposite in both halves: +340.3 % vs -20.0 %; -16.2 % vs +59.7 %
- PASS 4 earns more than the plain 20 days: +269.1 % vs +131.2 %
- FAIL 5 better Sharpe than all four coins: +0.68 vs +0.78
- PASS 6 smaller deepest fall than all four coins: 62.0 % vs 72.6 %
- PASS 7 still ahead at double cost: +236.0 %

What I take from it:

- Until the end of 2023 it looked like a discovery: +340.3 % in the calm mood and -20.0 % in the wild one. After that it turned around. Anyone who had
  stopped the test there would have believed it.
- The model finds the moods well enough. That calm is also the better time to hold coins was my assumption, and it did not last. The rises of late 2024 were
  wild.
- Against the plain 20 day rule the model won overall and lost the second half, -16.2 % against +61.5 %.
- All in and all out is costly: 46,590 USDT in fees.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 1,323.15, which counts dollars only and leaves out the coins still held, `totalCommissions`
46,590.39 and `maxDrawdownPercent` 62.03. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Several entries switch between regimes by ADX, efficiency or volatility (#3631, #5664). They set the border by hand. I found none that learns the
regimes from the data with a hidden Markov model.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-two-moods/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-two-moods/strategy -c Release -o ./data/two-moods/plugins
python examples/community/sireadell-two-moods/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-plain.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-double-cost.json
python examples/community/sireadell-two-moods/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
