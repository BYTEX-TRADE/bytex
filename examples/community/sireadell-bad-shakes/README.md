# Bad shakes

**Not run yet.** This version holds the rule, the controls and the pass marks.

Two coins swing equally hard. One does it by jumping up, the other by dropping. Most risk measures call them the same. Bollerslev, Li and
Zhao (2020) split the swings of shares into good and bad ones and found that shares with mostly bad swings earned more afterwards, and
those with good swings earned less. One reading is that people overpay for things that jump up, and run from things that drop.

This rule holds the coins people run from.

## Rule

Every 28 days, at the daily close, for each of twelve coins:

1. Square its last 28 daily changes. Add up the rises and the falls separately.
2. Its balance is (rises - falls) / (rises + falls), from -1 to 1. The size of the swings drops out.
3. Hold the four coins with the lowest balance, a quarter of the account each.

It isn't the same as buying losers. A coin that crept up for weeks and crashed once can be higher than before and still have a balance
near -1.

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
| rule | holds the four coins whose swings were most of all falls |
| good | holds the four coins whose swings were most of all rises |
| losers | holds the four coins that lost the most over the same 28 days |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the good shakes.
3. It earns more than the good shakes in both halves.
4. It earns more than the biggest losers.
5. It earns more than all twelve coins.
6. It has a better Sharpe than all twelve coins.
7. It is still ahead at double cost.

The paper used changes of five minutes within one week. Daily candles over four weeks are far coarser, so this tests the idea and not the
paper.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Our lottery entry, #7660, looks at a coin's single best day, and many entries buy after a fall. I found none that compares the good and the
bad half of a coin's swings.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-bad-shakes/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-bad-shakes/strategy -c Release -o ./data/bad-shakes/plugins
python examples/community/sireadell-bad-shakes/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/bad-shakes/plugins backtest --config examples/community/sireadell-bad-shakes/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/bad-shakes/plugins backtest --config examples/community/sireadell-bad-shakes/evidence/run-good.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/bad-shakes/plugins backtest --config examples/community/sireadell-bad-shakes/evidence/run-losers.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/bad-shakes/plugins backtest --config examples/community/sireadell-bad-shakes/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/bad-shakes/plugins backtest --config examples/community/sireadell-bad-shakes/evidence/run-double-cost.json
python examples/community/sireadell-bad-shakes/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
