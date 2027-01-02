# Young trends

**Result: the entry FAILS, with 3 of 7 pass marks met. From 2021 to November 2026 it made +96.5 % after costs with a deepest fall of 34.3 %. Old
trends made +159.2 %, and trends of any age +350.6 %. Trends did not die of old age here, and selling them for it cost a lot.**

Every trend rule I know asks one thing: is it going up? None asks how long it has been going up. Yet traders say all the time that a move is
"late". If trends die of old age, then the first month of a trend should pay better than the rest, and a rule could leave while the chart still
looks perfect.

So this one does leave. It sells a coin that is still rising, only because the trend turned 31 days old.

## Rule

A coin is in an uptrend while it closes above the average of its last 100 daily closes. The age of the trend is the number of days in a row
it has done so. One close at or below the average ends it, and the next one starts at day one.

Once a week, at the daily close, for each of twelve coins: the trend is 1 to 30 days old, hold the coin with one twelfth of the account. No
trend, or an older one, and that twelfth stays in dollars.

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
| rule | holds each coin whose uptrend is 1 to 30 days old |
| old | holds each coin whose uptrend is older than 30 days |
| any | holds each coin in an uptrend, whatever its age |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the old trends.
3. It earns more than the old trends in both halves.
4. It has a better Sharpe than trends of any age.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The young and the old control split the same trend rule in two. Together they are the third control, so the results show which part of a trend
made the money.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: young trends | +96.5 % | +30.3 % | +50.8 % | 34.3 % | +0.58 | 526 | 8,694 |
| control: old trends | +159.2 % | +203.2 % | -14.5 % | 60.0 % | +0.62 | 294 | 9,020 |
| control: trends of any age | +350.6 % | +275.1 % | +20.1 % | 64.1 % | +0.78 | 562 | 21,959 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +84.8 % | +26.0 % | +46.7 % | 35.3 % | +0.54 | 526 | 16,831 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 4 of 7 marks not met:

- PASS 1 ends ahead after costs: +96.5 %
- FAIL 2 earns more than the old trends: +96.5 % vs +159.2 %
- FAIL 3 earns more than the old trends in both halves: +30.3 % vs +203.2 %; +50.8 % vs -14.5 %
- FAIL 4 better Sharpe than trends of any age: +0.58 vs +0.78
- FAIL 5 better Sharpe than all twelve coins: +0.58 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 34.3 % vs 73.8 %
- PASS 7 still ahead at double cost: +84.8 %

What I take from it:

- Both halves of a trend made money. Leaving either one out was worse than taking the whole.
- The age did change something. Young trends made +30.3 % in the first half and +50.8 % in the second. Old ones made +203.2 % and then lost 14.5 %.
  The long trends of 2021 to 2023 paid late, and later trends ended sooner. Nobody could have known that in advance.
- The smaller fall, 34.3 %, comes with fewer coins held. A Sharpe of 0.58 against 0.78 for any age shows it wasn't a better deal.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 196,536.63, which counts dollars only and leaves out the coins still held, `totalCommissions`
8,693.94 and `maxDrawdownPercent` 34.28. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries hold a coin above an average, and some limit how long a trade may last. Here the clock belongs to the trend and not to the trade: a coin
with an old trend isn't bought at all. I found no entry that uses the age of a trend.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-young-trends/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-young-trends/strategy -c Release -o ./data/young-trends/plugins
python examples/community/sireadell-young-trends/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/young-trends/plugins backtest --config examples/community/sireadell-young-trends/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/young-trends/plugins backtest --config examples/community/sireadell-young-trends/evidence/run-old.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/young-trends/plugins backtest --config examples/community/sireadell-young-trends/evidence/run-any.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/young-trends/plugins backtest --config examples/community/sireadell-young-trends/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/young-trends/plugins backtest --config examples/community/sireadell-young-trends/evidence/run-double-cost.json
python examples/community/sireadell-young-trends/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
