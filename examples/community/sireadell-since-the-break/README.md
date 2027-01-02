# Since the break

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 it made +251.0 % after costs with a deepest fall of 52.7 %, against +165.0 % and
73.8 % for holding all twelve. But simply looking back 100 days every time made +291.5 %. Letting the data choose the look-back did not pay.**

Is a coin going up? It depends on how far you look back, and every trend rule has to pick a number: 20 days, 50, 200. The number is the
same in a quiet summer and in the week after a crash. This rule has no such number. It asks when the coin last became a different
coin, and looks only at the days since.

Adams and MacKay (2007) showed how to ask that. Every day, for every possible answer at once, you keep how likely it is that the last break was that many days
ago. A day that fits badly with the recent past makes a fresh break more likely.

## Rule

Once a week, at the daily close, for each of twelve coins:

1. Run the method over the last 300 daily changes. It expects a break about once in 100 days and watches both the drift and the size of the swings.
2. Take the most likely day of the last break.
3. The coin is higher than it was then: hold it with one twelfth of the account. Otherwise that twelfth stays in dollars.

There still is a number, the 100 days between breaks. But it is only a first guess and the data can overrule it.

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
| rule | holds each coin that is up since its last likely break |
| fixed | holds each coin that is up over the last 100 days |
| opposite | holds each coin that is down since its last likely break |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the last 100 days.
3. It earns more than the last 100 days in both halves.
4. It earns more than the coins that are down since the break.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The fixed control is the one to beat. It asks the same question over the same 100 days every time.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: since the last break | +251.0 % | +262.3 % | -3.1 % | 52.7 % | +0.71 | 744 | 29,278 |
| control: last 100 days | +291.5 % | +353.7 % | -13.7 % | 57.0 % | +0.72 | 503 | 22,684 |
| control: down since the break | -9.1 % | +19.9 % | -24.2 % | 53.9 % | +0.16 | 705 | 10,156 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +223.6 % | +248.1 % | -7.0 % | 53.9 % | +0.68 | 745 | 56,196 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +251.0 %
- FAIL 2 earns more than the last 100 days: +251.0 % vs +291.5 %
- FAIL 3 earns more than the last 100 days in both halves: +262.3 % vs +353.7 %; -3.1 % vs -13.7 %
- PASS 4 earns more than the coins that are down since the break: +251.0 % vs -9.1 %
- PASS 5 better Sharpe than all twelve coins: +0.71 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 52.7 % vs 73.8 %
- PASS 7 still ahead at double cost: +223.6 %

What I take from it:

- The rule is a decent trend rule, and the plain one is as good. Their Sharpe ratios are 0.71 and 0.72.
- It did lose less in the second half, -3.1 % against -13.7 %, and its deepest fall was a little smaller. That's what a quicker eye for breaks should do. It paid for it
  with 744 fills instead of 503.
- Coins that were down since their break lost 9.1 %, so the break points were not meaningless.
- 100 days is not a number I can claim is right either. It was my guess for how often coins change, and the fixed control got the same guess.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 351,019.88, which counts dollars only and leaves out the coins still held, `totalCommissions`
29,278.04 and `maxDrawdownPercent` 52.74. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

#4125 uses a CUSUM alarm to time a breakout, which also looks for a change. It trades the alarm itself. Here the break only says how far back to look. I
found no entry with a look-back that the data chooses.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-since-the-break/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-since-the-break/strategy -c Release -o ./data/since-the-break/plugins
python examples/community/sireadell-since-the-break/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-fixed.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/since-the-break/plugins backtest --config examples/community/sireadell-since-the-break/evidence/run-double-cost.json
python examples/community/sireadell-since-the-break/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
