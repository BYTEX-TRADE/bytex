# Make the case

**Result: all 7 pass marks are met. From 2021 to November 2026 it made +238.8 % after costs with a Sharpe of 0.65, against +165.0 % and 0.59 for
holding all twelve. The same evidence judged every 121 days made +159.0 %. But all of the profit came before 2024, the deepest fall was 62.1 %, and I
have run more than a dozen ideas on these coins, so a few will pass by luck.**

In 1943 Abraham Wald worked on how many shells you must test before you can accept a batch. His answer was not a number. Keep testing until
the evidence is strong enough for one side, and then stop. On average that takes about half the shells.

Trend rules look back a fixed number of days, whether the evidence came on day five or never came. This one holds a trial for each coin. The trial
ends when there is a case, and the verdict stands until the next one.

## Rule

For each of twelve coins two claims stand against each other: it drifts up by a tenth of its usual daily swing, or it drifts down by as much.
Every day:

1. Take the day's change, divide it by the coin's usual swing over the 60 days before, and multiply by 0.2. That is the evidence the day adds, for up if
   above zero and for down if below.
2. Add it up. When one side is nine times as likely as the other (the sum passes 2.197), the verdict falls and a new trial starts at zero.

Once a week, at the daily close: the last verdict was up, hold the coin with one twelfth of the account. Down, or no verdict yet, and that twelfth
stays in dollars.

Nine to one allows an error of one in ten on each side. It assumes normal and independent days. Coins have wilder days than that, so real errors will be
more common.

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
| rule | holds each coin whose last verdict was up, and ends a trial when one side is nine times as likely |
| clock | the same evidence, with a verdict every 121 days for the side that is ahead |
| against | holds each coin whose last verdict was down |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the verdict by the clock.
3. It earns more than the verdict by the clock in both halves.
4. It earns more than the coins judged down.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

A trial without any drift takes about 121 days on average. The clock control gets exactly that many, every time. It tests whether letting the
evidence choose the day is worth anything.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: verdict when proven | +238.8 % | +366.6 % | -27.4 % | 62.1 % | +0.65 | 262 | 8,046 |
| control: verdict by the clock | +159.0 % | +309.7 % | -36.8 % | 60.8 % | +0.57 | 254 | 7,267 |
| control: verdict was down | -7.2 % | -11.3 % | +4.6 % | 54.1 % | +0.11 | 140 | 1,308 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +229.8 % | +367.0 % | -29.4 % | 63.0 % | +0.65 | 263 | 15,960 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

All marks pass:

- PASS 1 ends ahead after costs: +238.8 %
- PASS 2 earns more than the verdict by the clock: +238.8 % vs +159.0 %
- PASS 3 earns more than the verdict by the clock in both halves: +366.6 % vs +309.7 %; -27.4 % vs -36.8 %
- PASS 4 earns more than the coins judged down: +238.8 % vs -7.2 %
- PASS 5 better Sharpe than all twelve coins: +0.65 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 62.1 % vs 73.8 %
- PASS 7 still ahead at double cost: +229.8 %

What I take from it:

- Letting the evidence choose the day was better than a fixed day in both halves. In the second half that only meant losing less, -27.4 %
  against -36.8 %.
- Coins judged down lost 7.2 % while the others made money, so the verdicts said something.
- It's still a slow trend rule. On average 42 % of the account was in dollars, and it still lost 62.1 % from top to bottom, because a verdict takes weeks.
- It trades little, 262 fills in six years. Twice the cost took off only 9 points.

Looked at afterwards, so not part of the marks: decided on the other six days of the week (`seed` 2 to 7 in `backtest.json`) it made between +172.0 % and
+264.5 %, with Sharpe ratios from 0.59 to 0.68 and deepest falls from 63.3 % to 64.6 %. On the worst of those days (`seed` 2) the Sharpe is no better than
that of holding all twelve.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 156,525.51, which counts dollars only and leaves out the coins still held, `totalCommissions`
8,045.79 and `maxDrawdownPercent` 62.11. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

#4125 uses Page's CUSUM, a relative of this test that raises an alarm when a drift begins. It restarts at zero whenever the evidence turns, and is one filter
among several for a breakout. Here two claims are weighed against each other and the verdict is the whole rule.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-make-the-case/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-make-the-case/strategy -c Release -o ./data/make-the-case/plugins
python examples/community/sireadell-make-the-case/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-clock.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-against.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/make-the-case/plugins backtest --config examples/community/sireadell-make-the-case/evidence/run-double-cost.json
python examples/community/sireadell-make-the-case/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
