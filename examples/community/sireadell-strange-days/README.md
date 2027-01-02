# Strange days

**Result: all 7 pass marks are met, but not by much. From 2021 to November 2026 it made +292.8 % after costs, against +165.0 % for holding all
twelve, with a deepest fall of 59.3 % against 73.8 %. Leaving after big moves instead of strange ones lost 46.5 %. Decided on another day of the
week, the same rule misses a mark on three days of six. Of the first ten ideas I ran on these coins two passed, so some luck is likely.**

Two coins that always move together suddenly go opposite ways. Each move is small, so nothing that watches volatility sees it, and still
something happened. In 1936 Mahalanobis worked out how to measure that, to compare skulls. Kritzman and Li (2010) used it on
markets and called it turbulence. They found that strange days come in clusters and pay badly.

This rule holds twelve coins and steps aside after a strange stretch.

## Rule

Every day gets a score: how far were the day's twelve changes from what is usual, where the 100 days before it say what is usual, both
for each coin and for each pair? A normal day scores about twelve.

Once a week, at the daily close:

1. Average the score over the last 10 days.
2. Compare it with the same average for each of the 180 days before.
3. Above three quarters of them: go to dollars. Otherwise hold all twelve in equal parts.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The weekly decision is taken at the close of Tuesday, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds all twelve, and goes to dollars after an unusual stretch |
| size | the same, but a stretch counts as unusual when the moves were large |
| opposite | holds all twelve only after an unusual stretch |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than leaving after big moves.
3. It earns more than leaving after big moves in both halves.
4. It earns more than its opposite.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The size control is the one to beat. It is the same rule with a simpler score, the average squared change. If the rule doesn't beat it,
then "strange" was only another word for "large".

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: out after strange days | +292.8 % | +529.9 % | -37.6 % | 59.3 % | +0.69 | 941 | 62,758 |
| control: out after big moves | -46.5 % | +41.7 % | -62.2 % | 81.7 % | +0.08 | 858 | 11,569 |
| control: in after strange days | -50.7 % | -45.4 % | -9.7 % | 75.4 % | -0.12 | 904 | 7,049 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +251.1 % | +489.8 % | -40.5 % | 61.1 % | +0.66 | 941 | 118,626 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

All marks pass:

- PASS 1 ends ahead after costs: +292.8 %
- PASS 2 earns more than leaving after big moves: +292.8 % vs -46.5 %
- PASS 3 earns more than leaving after big moves in both halves: +529.9 % vs +41.7 %; -37.6 % vs -62.2 %
- PASS 4 earns more than its opposite: +292.8 % vs -50.7 %
- PASS 5 better Sharpe than all twelve coins: +0.69 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 59.3 % vs 73.8 %
- PASS 7 still ahead at double cost: +251.1 %

What I take from it:

- Strange and large are not the same thing. The size control is the same rule with a simpler score, and it lost nearly half the
  account. That is the clearest result here.
- All the profit came before 2024. In the second half the rule lost 37.6 %, more than the 32.8 % of holding all twelve.
- It goes all in and all out, 941 fills and 62,758 USDT in fees.

Looked at afterwards, so not part of the marks: the rule decided on the other six days of the week (`seed` 2 to 7 in `backtest.json`).

| `seed` | Return | Deepest fall | Sharpe |
| --- | --- | --- | --- |
| 1, the entry | +292.8 % | 59.3 % | 0.69 |
| 2 | +316.9 % | 59.1 % | 0.70 |
| 3 | +160.5 % | 67.6 % | 0.57 |
| 4 | +190.7 % | 75.3 % | 0.60 |
| 5 | +139.8 % | 69.9 % | 0.55 |
| 6 | +234.3 % | 68.6 % | 0.64 |
| 7 | +199.5 % | 57.1 % | 0.61 |

All seven end ahead. Holding all twelve had a Sharpe of 0.59 and a deepest fall of 73.8 %, so days 3 and 5 miss the Sharpe mark and day 4 misses
the fall mark. The entry's day was one of the two best. I'd expect less than its figure.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 10,934.01, which counts dollars only and leaves out the coins still held, `totalCommissions`
62,758.31 and `maxDrawdownPercent` 59.32. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries step aside when volatility is high, which is close to the size control here. I found none that scores a day by how well it fits
the usual pattern of all coins at once.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-strange-days/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-strange-days/strategy -c Release -o ./data/strange-days/plugins
python examples/community/sireadell-strange-days/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-size.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/strange-days/plugins backtest --config examples/community/sireadell-strange-days/evidence/run-double-cost.json
python examples/community/sireadell-strange-days/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
