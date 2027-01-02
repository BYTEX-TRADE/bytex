# Cheap by the coin

**Not run yet.** This version holds the rule, the controls and the pass marks.

"It's only two cents, it just has to reach a dollar." The price of one coin says nothing about what a project is worth, because it depends on how many
coins there are. People fall for it anyway. Birru and Wang (2016) showed that investors expect far too much from shares with a low price
tag, and that it doesn't come true.

So low tags should be overpriced and do badly. But in crypto the crowd that believes in them may be large enough to be right for a while. This
rule takes the crowd's side and finds out.

## Rule

Every 28 days, at the daily close: hold the four of twelve coins with the lowest price for one coin in USDT, a quarter of the account each.

That is all. It uses no history, no volume and no chart.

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
| rule | holds the four coins with the lowest price for one coin |
| dear | holds the four coins with the highest price for one coin |
| first | holds the four coins that were cheapest on 1 January 2020, for good |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the dear coins.
3. It earns more than the dear coins in both halves.
4. It earns more than the coins that were cheap on day one.
5. It earns more than all twelve coins.
6. It has a better Sharpe than all twelve coins.
7. It is still ahead at double cost.

The ranking moves slowly, so the rule could simply be four lucky coins. The control that buys the cheapest four of the first day and never
changes its mind shows how much of the result that explains.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

I found no entry that uses the price of one coin as a signal. Our #387 uses round prices, which is about where orders gather and not about which coin
looks cheap.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-cheap-by-the-coin/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-cheap-by-the-coin/strategy -c Release -o ./data/cheap-by-the-coin/plugins
python examples/community/sireadell-cheap-by-the-coin/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-dear.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-first.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-double-cost.json
python examples/community/sireadell-cheap-by-the-coin/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
