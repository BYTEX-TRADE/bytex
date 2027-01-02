# Seen before

**Not run yet.** This version holds the rule, the controls and the pass marks.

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

Binance spot, daily candles, for BTC, ETH, BNB and XRP. They had the most USDT volume in the 92 days before 1 January 2020\n(the first four rows of `evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked.\n2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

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

Not run yet. The rules, the controls and the pass marks above were committed first.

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
