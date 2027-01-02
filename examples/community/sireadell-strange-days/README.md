# Strange days

**Not run yet.** This version holds the rule, the controls and the pass marks.

Two coins that always move together suddenly go opposite ways. Each move is small, so nothing that watches volatility sees it, and still
something happened. In 1936 Mahalanobis worked out how to measure that, to compare skulls. Kritzman and Li (2010) used it on
markets and called it turbulence. They found that strange days come in clusters and pay badly.

This rule holds twelve coins and steps aside after a strange stretch.

## Rule

Every day gets a score: how far were the day's twelve changes from what is usual, where the 100 days before it say what is usual, both
for each coin and for each pair? A normal day scores about twelve.

Once a week, at the daily close:

1. Average the score over the last 10 days.
2. Compare it with the same average for each of the 180 days before.
3. Above three quarters of them: go to dollars. Otherwise hold all twelve in equal parts.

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
| rule | holds all twelve, and goes to dollars after an unusual stretch |
| size | the same, but a stretch counts as unusual when the moves were large |
| opposite | holds all twelve only after an unusual stretch |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than leaving after big moves.
3. It earns more than leaving after big moves in both halves.
4. It earns more than its opposite.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The size control is the one to beat. It is the same rule with a simpler score, the average squared change. If the rule doesn't beat it,
then "strange" was only another word for "large".

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Many entries step aside when volatility is high, which is close to the size control here. I found none that scores a day by how well it fits
the usual pattern of all coins at once.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-strange-days/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-strange-days/strategy -c Release -o ./data/strange-days/plugins
python examples/community/sireadell-strange-days/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-size.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-double-cost.json
python examples/community/sireadell-strange-days/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
