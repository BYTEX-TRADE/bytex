# Make the case

**Not run yet.** This version holds the rule, the controls and the pass marks.

In 1943 Abraham Wald worked on how many shells you must test before you can accept a batch. His answer was not a number. Keep testing until
the evidence is strong enough for one side, and then stop. On average that takes about half the shells.

Trend rules look back a fixed number of days, whether the evidence came on day five or never came. This one holds a trial for each coin. The trial
ends when there is a case, and the verdict stands until the next one.

## Rule

For each of twelve coins two claims stand against each other: it drifts up by a tenth of its usual daily swing, or it drifts down by as much.
Every day:

1. Take the day's change, divide it by the coin's usual swing over the 60 days before, and multiply by 0.2. That is the evidence the day adds, for up if
   above zero and for down if below.
2. Add it up. When one side is nine times as likely as the other (the sum passes 2.197), the verdict falls and a new trial starts at zero.

Once a week, at the daily close: the last verdict was up, hold the coin with one twelfth of the account. Down, or no verdict yet, and that twelfth
stays in dollars.

Nine to one allows an error of one in ten on each side. It assumes normal and independent days. Coins have wilder days than that, so real errors will be
more common.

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
| rule | holds each coin whose last verdict was up, and ends a trial when one side is nine times as likely |
| clock | the same evidence, with a verdict every 121 days for the side that is ahead |
| against | holds each coin whose last verdict was down |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the verdict by the clock.
3. It earns more than the verdict by the clock in both halves.
4. It earns more than the coins judged down.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

A trial without any drift takes about 121 days on average. The clock control gets exactly that many, every time. It tests whether letting the
evidence choose the day is worth anything.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#4125 uses Page's CUSUM, a relative of this test that raises an alarm when a drift begins. It restarts at zero whenever the evidence turns, and is one filter
among several for a breakout. Here two claims are weighed against each other and the verdict is the whole rule.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-make-the-case/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-make-the-case/strategy -c Release -o ./data/make-the-case/plugins
python examples/community/sireadell-make-the-case/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-clock.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-against.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-double-cost.json
python examples/community/sireadell-make-the-case/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
