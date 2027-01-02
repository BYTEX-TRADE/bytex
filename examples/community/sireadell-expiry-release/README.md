# Expiry release

**Not run yet.** This version holds the rule, the controls and the pass marks.

On the last Friday of each month, at 08:00 UTC, the monthly options on Bitcoin and Ether expire. Traders like to say that the price is held in place
before that day, because the firms that sold the options keep buying dips and selling rises to cover themselves. Then the options are gone, the
hands let go, and the price is free to move.

If that is true and the move tends to be up, the week after expiry should be the one to own. It's said often enough. I wanted to see it
counted.

## Rule

At the close of the last Friday of the month, buy BTC and ETH in equal parts. Sell both at the close of the next Friday. Hold dollars for the rest of
the month.

There is no signal and no chart, only the calendar. Options data isn't used, so this can't say whether anything was really held in place.

## Test, fixed before the first run

Binance spot, daily candles, for BTC and ETH, the two coins with a large options market. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds both coins for the seven days after the last Friday of the month |
| before | holds both for the seven days that end on that Friday |
| later | holds both for the seven days that begin a week after that Friday |
| everything | holds both in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the week before.
3. It earns more than the week before in both halves.
4. It earns more than the week that starts later.
5. It has a better Sharpe than holding every week.
6. It has a smaller deepest fall than holding every week.
7. It is still ahead at double cost.

The week before and the week after next are held in exactly the same way. They cost about the same and carry the same kind of risk.

With 71 months, one wild week can decide the result.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#4352 insures coins with options. Our #4137 and #7609 look at hours and weekdays. I found no entry that trades around the day options
expire.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-expiry-release/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-expiry-release/strategy -c Release -o ./data/expiry-release/plugins
python examples/community/sireadell-expiry-release/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-before.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-later.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-double-cost.json
python examples/community/sireadell-expiry-release/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
