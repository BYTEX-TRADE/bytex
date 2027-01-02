# Since the break

**Not run yet.** This version holds the rule, the controls and the pass marks.

Is a coin going up? It depends on how far you look back, and every trend rule has to pick a number: 20 days, 50, 200. The number is the
same in a quiet summer and in the week after a crash. This rule has no such number. It asks when the coin last became a different
coin, and looks only at the days since.

Adams and MacKay (2007) showed how to ask that. Every day, for every possible answer at once, you keep how likely it is that the last break was that many days
ago. A day that fits badly with the recent past makes a fresh break more likely.

## Rule

Once a week, at the daily close, for each of twelve coins:

1. Run the method over the last 300 daily changes. It expects a break about once in 100 days and watches both the drift and the size of the swings.
2. Take the most likely day of the last break.
3. The coin is higher than it was then: hold it with one twelfth of the account. Otherwise that twelfth stays in dollars.

There still is a number, the 100 days between breaks. But it is only a first guess and the data can overrule it.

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
| rule | holds each coin that is up since its last likely break |
| fixed | holds each coin that is up over the last 100 days |
| opposite | holds each coin that is down since its last likely break |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the last 100 days.
3. It earns more than the last 100 days in both halves.
4. It earns more than the coins that are down since the break.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The fixed control is the one to beat. It asks the same question over the same 100 days every time.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#4125 uses a CUSUM alarm to time a breakout, which also looks for a change. It trades the alarm itself. Here the break only says how far back to look. I
found no entry with a look-back that the data chooses.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-since-the-break/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-since-the-break/strategy -c Release -o ./data/since-the-break/plugins
python examples/community/sireadell-since-the-break/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-fixed.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-double-cost.json
python examples/community/sireadell-since-the-break/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
