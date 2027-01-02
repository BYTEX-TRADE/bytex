# One big trade

**Not run yet.** This version holds the rule, the controls and the pass marks.

Twelve coins look like twelve bets. On some days they are one. When everything moves in step, one piece of bad news hits all of it, and
there is nobody on the other side of the market who isn't hit too. Kritzman, Li, Page and Rigobon (2011) measured this for shares
and houses. They found that most of the worst falls came after the shared part had gone up.

This rule holds the basket while coins still have minds of their own.

## Rule

Once a week, at the daily close:

1. Take the last 60 daily changes of the twelve coins and work out how closely each pair moves together.
2. Work out what part of all that movement is one single shared movement (the largest eigenvalue of the correlations, divided by twelve).
   It would be 8 % for coins with no link and 100 % if they all moved as one.
3. Compare it with the same number on each of the last 180 days. Above more than half of them: go to dollars. Otherwise hold all twelve in
   equal parts.

It says nothing about direction. Coins that all rise in step count as one trade too.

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
| rule | holds all twelve while their shared movement is at or below its middle value |
| loud | the same with the average variance of the coins instead |
| opposite | holds all twelve while their shared movement is above its middle value |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than its opposite.
3. It earns more than its opposite in both halves.
4. It earns more than leaving when loud.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The opposite control holds the same basket on exactly the other weeks. If the idea is right, those weeks should be the bad ones. The loud
control checks that the shared part isn't just volatility again.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#3083 lets a rotation trade only while three coins spread far enough apart. Many entries step aside when volatility is high, which is the loud control here. I
found none that measures the one shared movement behind all coins.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-one-big-trade/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-one-big-trade/strategy -c Release -o ./data/one-big-trade/plugins
python examples/community/sireadell-one-big-trade/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-loud.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-double-cost.json
python examples/community/sireadell-one-big-trade/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
