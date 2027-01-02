# Who leads

**Not run yet.** This version holds the rule, the controls and the pass marks.

Google once ranked web pages by a simple thought: a page matters when pages that matter link to it. I do the same with coins. Coin A
"links" to coin B when A tends to do today what B did yesterday. A coin ranks high when many coins follow it, and higher still when
its followers are followed too. Then the question: does it help to listen to the leaders and not to the crowd?

## Rule

Once a week, at the daily close:

1. Over the last 90 days, correlate each coin's daily change with every other coin's change of the day before. Below zero counts as zero.
2. Run PageRank over those links with the usual damping of 0.85. The ranks add up to one.
3. Take the change of each coin over the last 7 days and average it, weighted by rank.
4. Above zero: hold all twelve coins in equal parts. Otherwise hold dollars.

The rank decides only when to be in, never which coin to hold. So every control below holds the same things and differs in timing alone.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds all twelve when the last week of the coins, weighted by rank, is up, else dollars |
| average | the same with equal weights |
| btc-decides | the same with BTC's last week alone |
| everything | holds all twelve in equal parts all the time |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the plain average.
3. It earns more than the plain average in both halves.
4. It earns more than BTC alone deciding.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#2404 buys ETH after BTC moved, and #5129 quotes ETH across venues by a lead. Both fix the leader in advance. Here nobody is named: the
ranking finds the leaders and may change them every week. I found no entry that ranks coins as a network.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-who-leads/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-who-leads/strategy -c Release -o ./data/who-leads/plugins
python examples/community/sireadell-who-leads/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-average.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-btc-decides.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-double-cost.json
python examples/community/sireadell-who-leads/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
