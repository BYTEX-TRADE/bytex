# Count the records

**Not run yet.** This version holds the rule, the controls and the pass marks.

Sports statisticians know how often a record should fall by pure chance. There is a formula for prices too: if a price has no direction,
the number of record highs it sets in 100 days follows one fixed distribution, whether its moves are large or small (Majumdar and Ziff,
2008). So I can ask a cleaner question than "did it rise?". Did it break its record more often than luck would?

One big jump gives one record. A slow climb gives dozens. This rule wants the second kind.

## Rule

Once a week, at the daily close, for each of twelve coins:

1. Go through its last 101 closes and count the ones above every earlier close in that window. The first close counts as one.
2. A coin toss price reaches the count N with a known chance. Take the smallest N it reaches at most 10 % of the time. The code works it
   out from the formula, and nothing is fitted to market data.
3. The coin reached N: hold it with one twelfth of the account. It did not: that twelfth stays in dollars.

The formula assumes up and down are equally likely and days are independent. Real coins break both a little, so "10 %" is a yardstick
and not an exact error rate.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds each coin that set more record highs than a directionless price would |
| climb | holds as many coins as the rule, but those with the largest gain over the same 100 days |
| lows | holds each coin that set too many record lows |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the biggest climbers.
3. It earns more than the biggest climbers in both halves.
4. It earns more than the record lows.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The climb control is the one to beat. It always holds the same number of coins on the same days, but picks by gain. If the rule cannot
beat it, counting records adds nothing to plain momentum.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Many entries buy one new high, such as the 20 day breakouts. #2295 works with the distance to a one-year high. I found none that counts
records or compares the count with chance.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-count-the-records/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-count-the-records/strategy -c Release -o ./data/count-the-records/plugins
python examples/community/sireadell-count-the-records/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-climb.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-lows.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-double-cost.json
python examples/community/sireadell-count-the-records/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
