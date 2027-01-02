# Quiet followers

**Not run yet.** This version holds the rule, the controls and the pass marks.

When the market rises by 1 %, some coins rise by 2 % and some by half. Theory says you must be paid for the loud ones. In practice, people who want
more excitement than their account allows buy the loud ones and push their price up. Black saw it in shares in 1972, and Frazzini and Pedersen
(2014) found it in nearly every market they looked at: per unit of risk, the quiet followers paid better.

Crypto is full of people who want more excitement than their account allows.

## Rule

Every 28 days, at the daily close:

1. Take the last 120 daily changes. The market is all twelve coins in equal parts.
2. Work out each coin's beta, which is how much it moved on average when the market moved by one.
3. Hold the four coins with the lowest beta, a quarter of the account each.

The paper also borrows money to lift the quiet side to full market risk, and shorts the loud side. This account does neither.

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
| rule | holds the four coins with the lowest beta over the last 120 days |
| loud | holds the four coins with the highest beta |
| calm | holds the four coins that swung least |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It has a better Sharpe than the loud followers.
3. It earns more than the loud followers.
4. It has a better Sharpe than the calmest coins.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

A coin with a low beta is often just a calm coin. The third control holds the calmest four, to see if following little is worth anything beyond that.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

#5606 uses beta to take Bitcoin's move out of each coin and trades what is left. #5432 uses it to size a hedge. Our #7660 has a control with the
calmest coins. I found none that picks coins for a low beta.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-quiet-followers/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-quiet-followers/strategy -c Release -o ./data/quiet-followers/plugins
python examples/community/sireadell-quiet-followers/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/quiet-followers/plugins backtest --config examples/community/sireadell-quiet-followers/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/quiet-followers/plugins backtest --config examples/community/sireadell-quiet-followers/evidence/run-loud.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/quiet-followers/plugins backtest --config examples/community/sireadell-quiet-followers/evidence/run-calm.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/quiet-followers/plugins backtest --config examples/community/sireadell-quiet-followers/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/quiet-followers/plugins backtest --config examples/community/sireadell-quiet-followers/evidence/run-double-cost.json
python examples/community/sireadell-quiet-followers/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
