# Moonstruck

**Not run yet.** This version holds the rule, the controls and the pass marks.

This sounds like a joke and it has a serious paper behind it. Yuan, Zheng and Zhu (2006) looked at shares in 48 countries and found that they earned more in the
days around a new moon than around a full moon, by 3 to 5 % a year. Their guess is mood: people sleep worse and feel gloomier at a full moon.

Coins are traded by people, at night, all over the world. If the moon moves any market it should be this one. And if it doesn't, then this entry shows how good a
rule with nothing behind it can look.

## Rule

The phase comes from one known new moon (6 January 2000, 18:14 UTC) and the average lunar month of 29.530588853 days. That is right to
within about 15 hours.

At the daily close: in the half of the month around the new moon, hold BTC and ETH in equal parts. In the half around the full moon, hold dollars.

## Test, fixed before the first run

Binance spot, daily candles, for BTC and ETH, the two largest coins. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds both coins in the half of the lunar month around the new moon |
| full | holds both in the other half, around the full moon |
| growing | holds both from new moon to full moon |
| everything | holds both in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the full moon half.
3. It earns more than the full moon half in both halves.
4. It earns more than the growing half.
5. It has a better Sharpe than holding all the time.
6. It has a smaller deepest fall than holding all the time.
7. It is still ahead at double cost.

The two halves are held for the same time at the same cost. The growing half is there as a check. Nobody claims anything about it, so a large result
there shows how much chance alone can do.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Our #4137 and #7609 look at hours and weekdays, and some entries trade by sessions. I found none that uses the moon.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-moonstruck/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-moonstruck/strategy -c Release -o ./data/moonstruck/plugins
python examples/community/sireadell-moonstruck/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-full.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-growing.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-double-cost.json
python examples/community/sireadell-moonstruck/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
