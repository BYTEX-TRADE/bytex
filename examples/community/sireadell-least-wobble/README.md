# Least wobble

**Not run yet.** This version holds the rule, the controls and the pass marks.

Nobody can say which coin will rise. How much coins swing, and which ones swing together, changes much more slowly. Markowitz (1952)
showed how to turn that into the one mix that moves least as a whole. In shares that mix has often earned about as much as the market
with far less risk (Clarke, de Silva and Thorley, 2006). I wanted to know if it holds for coins, where nearly everything follows Bitcoin.

The rule has no view on direction. It never looks at whether a coin went up or down.

## Rule

Every 28 days, at the daily close:

1. Take the last 120 daily changes of the twelve coins and work out how much each one swings and how much each pair swings together.
2. Find the shares, none below zero and adding up to one, whose mix would have swung least over those days.
3. Hold that mix.

Most coins usually get nothing. A coin gets money for being calm, or for going its own way.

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
| rule | holds the mix that would have moved least over the last 120 days |
| alone | gives each coin a part by one over its own variance, blind to which coins move together |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It swings less than all twelve coins.
3. It swings less than the calm coins alone.
4. It has a better Sharpe than all twelve coins.
5. It has a better Sharpe than the calm coins alone.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The second control is the one to beat. It also prefers calm coins but ignores which ones move together. If the rule is no calmer than
that, the whole calculation was for nothing.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Several entries size their positions by one over each coin's own volatility (#3436, #3460), which is close to the second control here. I
found none that uses how coins move together to find the calmest mix.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-least-wobble/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-least-wobble/strategy -c Release -o ./data/least-wobble/plugins
python examples/community/sireadell-least-wobble/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-alone.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-double-cost.json
python examples/community/sireadell-least-wobble/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
