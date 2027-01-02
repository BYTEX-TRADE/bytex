# Same month, last years

**Not run yet.** This version holds the rule, the controls and the pass marks.

Heston and Sadka (2008) found something odd in shares. A share that did well in March tends to do well in March again, years later, and
it has little to do with how it did in the other eleven months. Coins have their own calendar: yearly conferences, tax dates, planned
upgrades. This rule asks whether a coin has good and bad months of its own.

Most seasonal rules ask when to hold the market. This one is always invested and only asks which coins to hold this month.

## Rule

On the last day of each month, at the daily close:

1. Take the coming month. For each of twelve coins, average its change in that month over all earlier years in the data, from the month's
   first open to its last close.
2. Hold the four coins with the best average, a quarter of the account each, for the whole month.

The data begins in January 2020, so the first picks rest on two earlier years and the last ones on six. That is very little. If there is an
effect it has to be strong to show.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 and 2021 only fill the history, so every month has at least two earlier years.

The test runs from 31 December 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds the four coins with the best average in the coming month in earlier years |
| others | holds the four coins with the best average in all the other months so far |
| worst | holds the four coins with the worst average in the coming month in earlier years |
| everything | holds all twelve in equal parts, reset every month |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than all twelve coins.
3. It earns more than the best in other months.
4. It earns more than the worst in this month.
5. It earns more than the worst in this month in both halves.
6. It has a better Sharpe than all twelve coins.
7. It is still ahead at double cost.

The control with the other months is there because a good coin is good in most months. If the rule only finds good coins, that control finds
them too.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Our #4137 and #7609 look at hours and weekdays, and a few entries trade a fixed part of the day or week. I found none that ranks coins by the
same calendar month in earlier years.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-same-month-last-years/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-same-month-last-years/strategy -c Release -o ./data/same-month-last-years/plugins
python examples/community/sireadell-same-month-last-years/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-others.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-worst.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-double-cost.json
python examples/community/sireadell-same-month-last-years/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
