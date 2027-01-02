# Streaky or choppy

**Not run yet.** This version holds the rule, the controls and the pass marks.

After a good week, should you stay in or get out? Trend traders say stay, and bounce traders say get out. Both can be right about different coins
at different times. This rule doesn't choose a side. It looks at how the coin has been behaving and lets that decide.

The tool is old. Wald and Wolfowitz (1940) asked when a row of pluses and minuses is too orderly or too jumpy to be chance. Long streaks give few
runs. Flipping back and forth gives many.

## Rule

Once a week, at the daily close, for each of four coins:

1. Write the last 60 daily changes as a row of ups and downs, and count the runs.
2. Compare with the number chance would give for that many ups and downs. Fewer means streaky, more means choppy.
3. Streaky: hold the coin if it rose over the last week. Choppy: hold it if it did not rise.
4. Each coin has a quarter of the account. What isn't held stays in dollars.

The size of the moves is never used. Most of the time the difference from chance is small, and the rule still takes a side.

## Test, fixed before the first run

Binance spot, daily candles, for BTC, ETH, BNB and XRP. They had the most USDT volume in the 92 days before 1 January 2020
(the first four rows of `evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked.
2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | follows the last week of a streaky coin and bets against that of a choppy one |
| swapped | follows choppy coins and bets against streaky ones |
| follow | holds each coin that rose in the last week |
| against | holds each coin that did not rise in the last week |
| everything | holds all four in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the wrong way round.
3. It earns more than the wrong way round in both halves.
4. It earns more than always following.
5. It earns more than always betting against.
6. It has a better Sharpe than all four coins.
7. It is still ahead at double cost.

The control with the sides swapped is the one that matters. It uses the same coins and the same signals with the test read the wrong way round. If the
test knows anything, the rule must beat it.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Many entries switch between trend and bounce by volatility, ADX or the Hurst exponent (#4161). Those look at how large or how directed the moves are. I
found none that counts runs.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-streaky-or-choppy/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-streaky-or-choppy/strategy -c Release -o ./data/streaky-or-choppy/plugins
python examples/community/sireadell-streaky-or-choppy/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/evidence/run-swapped.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/evidence/run-follow.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/evidence/run-against.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/streaky-or-choppy/plugins backtest --config examples/community/sireadell-streaky-or-choppy/evidence/run-double-cost.json
python examples/community/sireadell-streaky-or-choppy/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
