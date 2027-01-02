# Five hundred managers

**Not run yet.** This version holds the rule, the controls and the pass marks.

Hire 500 managers. Each one picks a fixed mix of twelve coins on the first day and never changes it. Then give them money in
proportion to what they have earned. You never have to know who is good. This is Thomas Cover's universal portfolio (1991), and it
comes with a proof: day by day, before costs, this account earns exactly the average of all 500. If a few managers do enormously
well, the average follows them.

## Rule

1. Draw 500 mixes of the twelve coins, spread evenly over all ways to split one dollar. The seed is fixed.
2. Work out what each mix would have earned since 1 January 2020, reset to its shares every day, without costs.
3. Once a week, hold the average of the 500 mixes, each weighted by its earnings so far.

All the money is in coins all the time. The rule never goes to dollars, so a falling market takes it down.

**What the proof does not say.** The gap to the best manager shrinks only over very long times when there are twelve coins, and trading
once a week with fees breaks the exact identity. A test in this folder checks the identity itself, day by day and without costs.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds the average mix of 500 managers, weighted by what each has earned |
| winner | copies the single manager who has earned the most so far |
| everything | holds the plain average of the 500 mixes, close to one twelfth each |
| other-managers | the rule with another draw of managers |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than equal say.
3. It earns more than equal say in both halves.
4. It has a better Sharpe than equal say.
5. It has a smaller deepest fall than the best manager.
6. It has a better Sharpe than the best manager.
7. It is still ahead at double cost.

Equal say is the one to beat: if past earnings tell nothing about the future, weighting by them is wasted work.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

I found no entry that uses a universal portfolio or weights many fixed mixes by their wealth. #7582, also mine, keeps one fixed basket.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-five-hundred-managers/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-five-hundred-managers/strategy -c Release -o ./data/five-hundred-managers/plugins
python examples/community/sireadell-five-hundred-managers/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-winner.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-other-managers.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-double-cost.json
python examples/community/sireadell-five-hundred-managers/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
