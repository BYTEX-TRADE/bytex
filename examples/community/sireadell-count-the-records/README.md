# Count the records

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 it made +71.7 % after costs with a deepest fall of only
15.4 %, against +165.0 % and 73.8 % for holding all twelve. But picking the same number of coins by plain gain made +98.3 %. Counting
records chose worse coins than looking at the gain.**

Sports statisticians know how often a record should fall by pure chance. There is a formula for prices too: if a price has no direction,
the number of record highs it sets in 100 days follows one fixed distribution, whether its moves are large or small (Majumdar and Ziff,
2008). So I can ask a cleaner question than "did it rise?". Did it break its record more often than luck would?

One big jump gives one record. A slow climb gives dozens. This rule wants the second kind.

## Rule

Once a week, at the daily close, for each of twelve coins:

1. Go through its last 101 closes and count the ones above every earlier close in that window. The first close counts as one.
2. A coin toss price reaches the count N with a known chance. Take the smallest N it reaches at most 10 % of the time. The code works it
   out from the formula, which gives 23, and nothing is fitted to market data.
3. The coin reached N: hold it with one twelfth of the account. It did not: that twelfth stays in dollars.

The formula assumes up and down are equally likely and days are independent. Real coins break both a little, so "10 %" is a yardstick
and not an exact error rate.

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
| rule | holds each coin that set more record highs than a directionless price would |
| climb | holds as many coins as the rule, but those with the largest gain over the same 100 days |
| lows | holds each coin that set too many record lows |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the biggest climbers.
3. It earns more than the biggest climbers in both halves.
4. It earns more than the record lows.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The climb control is the one to beat. It always holds the same number of coins on the same days, but picks by gain. If the rule cannot
beat it, counting records adds nothing to plain momentum.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: too many records | +71.7 % | +97.5 % | -13.0 % | 15.4 % | +0.71 | 149 | 3,011 |
| control: biggest climbers | +98.3 % | +136.9 % | -16.3 % | 19.4 % | +0.80 | 163 | 3,673 |
| control: too many record lows | +30.9 % | +20.9 % | +8.2 % | 7.8 % | +0.82 | 72 | 1,025 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +69.2 % | +96.0 % | -13.6 % | 16.0 % | +0.69 | 150 | 5,977 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +71.7 %
- FAIL 2 earns more than the biggest climbers: +71.7 % vs +98.3 %
- FAIL 3 earns more than the biggest climbers in both halves: +97.5 % vs +136.9 %; -13.0 % vs -16.3 %
- PASS 4 earns more than the record lows: +71.7 % vs +30.9 %
- PASS 5 better Sharpe than all twelve coins: +0.71 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 15.4 % vs 73.8 %
- PASS 7 still ahead at double cost: +69.2 %

What I take from it:

- The small fall is mostly dollars. Each coin gets one twelfth at most, and in many weeks few coins qualify.
- The climb control holds the same number of coins on the same days and did better overall. The second half went to the rule, -13.0 % against
  -16.3 %, but both lost.
- Coins with too many record lows also made money, +30.9 %, and with a better Sharpe than the rule. That doesn't fit the story of a steady climb that
  goes on.
- Nearly all of the profit came before 2024. Since then the rule has lost 13.0 %.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 171,737.37, which counts dollars only and leaves out the coins still held, `totalCommissions`
3,010.52 and `maxDrawdownPercent` 15.40. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries buy one new high, such as the 20 day breakouts. #2295 works with the distance to a one-year high. I found none that counts
records or compares the count with chance.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-count-the-records/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-count-the-records/strategy -c Release -o ./data/count-the-records/plugins
python examples/community/sireadell-count-the-records/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-climb.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-lows.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/count-the-records/plugins backtest --config examples/community/sireadell-count-the-records/evidence/run-double-cost.json
python examples/community/sireadell-count-the-records/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
