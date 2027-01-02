# Streaky or choppy

**Result: the entry FAILS, with none of its 7 pass marks met. From 2021 to November 2026 it lost 8.9 % after costs while holding the four coins made
+483.7 %. The same rule with its two sides swapped made +424.6 %, so the test was not just useless here. It pointed the wrong way.**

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
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The weekly decision is taken at the close of Tuesday, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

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

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: follow streaky, fade choppy | -8.9 % | -0.7 % | -8.3 % | 66.5 % | +0.15 | 710 | 32,443 |
| control: the wrong way round | +424.6 % | +275.0 % | +39.9 % | 52.2 % | +0.89 | 733 | 97,327 |
| control: always follow | +47.1 % | +203.8 % | -51.6 % | 64.9 % | +0.36 | 737 | 59,857 |
| control: always against | +189.7 % | +13.2 % | +156.0 % | 64.5 % | +0.63 | 688 | 49,802 |
| control: all four | +483.7 % | +277.1 % | +54.8 % | 72.6 % | +0.78 | 248 | 5,032 |
| rule at double cost | -28.9 % | -11.7 % | -19.5 % | 68.0 % | +0.04 | 710 | 57,314 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 7 of 7 marks not met:

- FAIL 1 ends ahead after costs: -8.9 %
- FAIL 2 earns more than the wrong way round: -8.9 % vs +424.6 %
- FAIL 3 earns more than the wrong way round in both halves: -0.7 % vs +275.0 %; -8.3 % vs +39.9 %
- FAIL 4 earns more than always following: -8.9 % vs +47.1 %
- FAIL 5 earns more than always betting against: -8.9 % vs +189.7 %
- FAIL 6 better Sharpe than all four coins: +0.15 vs +0.78
- FAIL 7 still ahead at double cost: -28.9 %

What I take from it:

- A coin with long streaks in its last 60 days was not a coin to follow for the next week, and one that flipped back and forth was not one to bet
  against.
- It's tempting to post the swapped version instead. It was a control, I see its result only now, and it still earned less than holding
  the four coins. I leave it as a control.
- The test looks at single days and the bet is on a whole week. A coin can have streaky days and weeks that turn around. I should have thought of that
  before.
- It traded 710 times and paid 32,443 USDT in fees.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 3,470.38, which counts dollars only and leaves out the coins still held, `totalCommissions`
32,442.67 and `maxDrawdownPercent` 66.48. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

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
