# Same month, last years

**Result: the entry FAILS, with 2 of 7 pass marks met. From 2022 to November 2026 it lost 59.6 % after costs. Holding all twelve lost 52.7 % and Bitcoin made
+28.8 %. The coins that did best in the same month of earlier years did better than the ones that did worst, which lost 87.8 %, but that is no reason to hold either.**

Heston and Sadka (2008) found something odd in shares. A share that did well in March tends to do well in March again, years later, and
it has little to do with how it did in the other eleven months. Coins have their own calendar: yearly conferences, tax dates, planned
upgrades. This rule asks whether a coin has good and bad months of its own.

Most seasonal rules ask when to hold the market. This one is always invested and only asks which coins to hold this month.

## Rule

On the last day of each month, at the daily close:

1. Take the coming month. For each of twelve coins, average its change in that month over all earlier years in the data, from the month's
   first open to its last close.
2. Hold the four coins with the best average, a quarter of the account each, for the whole month.

The data begins in January 2020, so the first picks rest on two earlier years and the last ones on six. That is very little. If there is an
effect it has to be strong to show.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 and 2021 only fill the history, so every month has at least two earlier years.

The test runs from 31 December 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

Days and months are UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds the four coins with the best average in the coming month in earlier years |
| others | holds the four coins with the best average in all the other months so far |
| worst | holds the four coins with the worst average in the coming month in earlier years |
| everything | holds all twelve in equal parts, reset every month |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than all twelve coins.
3. It earns more than the best in other months.
4. It earns more than the worst in this month.
5. It earns more than the worst in this month in both halves.
6. It has a better Sharpe than all twelve coins.
7. It is still ahead at double cost.

The control with the other months is there because a good coin is good in most months. If the rule only finds good coins, that control finds
them too.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: best in this month | -59.6 % | -58.6 % | -2.3 % | 73.8 % | +0.02 | 522 | 6,325 |
| control: best in other months | -74.2 % | -45.7 % | -52.4 % | 75.5 % | -0.06 | 232 | 1,827 |
| control: worst in this month | -87.8 % | -50.3 % | -75.4 % | 88.3 % | -0.32 | 469 | 5,221 |
| control: all twelve | -52.7 % | -24.6 % | -37.3 % | 70.4 % | +0.04 | 99 | 416 |
| rule at double cost | -64.1 % | -60.9 % | -8.2 % | 74.8 % | -0.02 | 521 | 11,896 |
| BTC bought and held | +28.8 % |  |  | 66.9 % | +0.35 |  |  |

The first half is January 2022 to June 2024. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 5 of 7 marks not met:

- FAIL 1 ends ahead after costs: -59.6 %
- FAIL 2 earns more than all twelve coins: -59.6 % vs -52.7 %
- PASS 3 earns more than the best in other months: -59.6 % vs -74.2 %
- PASS 4 earns more than the worst in this month: -59.6 % vs -87.8 %
- FAIL 5 earns more than the worst in this month in both halves: -58.6 % vs -50.3 %; -2.3 % vs -75.4 %
- FAIL 6 better Sharpe than all twelve coins: +0.02 vs +0.04
- FAIL 7 still ahead at double cost: -64.1 %

What I take from it:

- The order is the one the idea predicts: best in this month, then best in other months, then worst in this month. But it isn't steady. Up to June 2024
  the best did worse than the worst.
- In the second half the gap was large, -2.3 % against -75.4 %. By then each month rested on four to six earlier years instead of two. That would fit, and so would luck.
- All of these baskets lost. Most of the twelve coins were near a top when the test began and never came back.
- It replaces nearly everything each month, and 522 fills cost 6,325 USDT.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 952.30, which counts dollars only and leaves out the coins still held, `totalCommissions`
6,325.19 and `maxDrawdownPercent` 73.76. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Our #4137 and #7609 look at hours and weekdays, and a few entries trade a fixed part of the day or week. I found none that ranks coins by the
same calendar month in earlier years.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-same-month-last-years/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-same-month-last-years/strategy -c Release -o ./data/same-month-last-years/plugins
python examples/community/sireadell-same-month-last-years/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-others.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-worst.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/same-month-last-years/plugins backtest --config examples/community/sireadell-same-month-last-years/evidence/run-double-cost.json
python examples/community/sireadell-same-month-last-years/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
