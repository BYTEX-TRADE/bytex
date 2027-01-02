# Two moods

**Not run yet.** This version holds the rule, the controls and the pass marks.

Suppose the market has two moods, a calm one and a wild one. Nobody can see which one it is in. But calm moods make small days and wild moods make large ones,
and moods last. From a row of days you can work out how likely each mood is, and even what the moods are like, without being told
either. Hamilton (1989) did this for booms and recessions.

Many rules here ask how wild the last days were. This one asks which mood made them. One large day in a quiet month need not mean
anything.

## Rule

Once a week, at the daily close:

1. Take the last 300 daily changes of four coins held in equal parts.
2. Learn two moods from them, each with its own average, its own swing and its own chance of lasting another day. The learning is the method of Baum and
   Welch, 60 rounds from the same start each time.
3. Work out how likely the calm mood is today. More than one half: hold the four coins in equal parts. Otherwise hold dollars.

Calm is the mood that swings less. Whether it is also the one that earns more is what the test is for.

## Test, fixed before the first run

Binance spot, daily candles, for BTC, ETH, BNB and XRP. They had the most USDT volume in the 92 days before 1 January 2020\n(the first four rows of `evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked.\n2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds all four while the calm mood is more likely than not |
| plain | holds all four while the last 20 days swung less than the last 300 |
| opposite | holds all four while the wild mood is more likely |
| everything | holds all four in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than its opposite.
3. It earns more than its opposite in both halves.
4. It earns more than the plain 20 days.
5. It has a better Sharpe than all four coins.
6. It has a smaller deepest fall than all four coins.
7. It is still ahead at double cost.

The plain control is the one to beat. It compares the swings of the last 20 days with those of the last 300, which needs one line of code and no model.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Several entries switch between regimes by ADX, efficiency or volatility (#3631, #5664). They set the border by hand. I found none that learns the
regimes from the data with a hidden Markov model.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-two-moods/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-two-moods/strategy -c Release -o ./data/two-moods/plugins
python examples/community/sireadell-two-moods/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-plain.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/two-moods/plugins backtest --config examples/community/sireadell-two-moods/evidence/run-double-cost.json
python examples/community/sireadell-two-moods/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
