# Quiet followers

**Result: all 7 pass marks are met. From 2021 to November 2026 it made +1,021.4 % after costs with a Sharpe of 0.98. The loud followers lost 9.4 % and
holding all twelve made +143.0 %. But two coins, XRP and TRX, earned more than the whole profit between them, while ETH lost a lot. The deepest fall was 66.9 %, and
the plain calmest coins did nearly as well.**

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
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

The first decision in the test is at the close of 12 January 2021, a Tuesday, and then every 28 days, UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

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

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: quiet followers | +1021.4 % | +442.7 % | +106.6 % | 66.9 % | +0.98 | 248 | 27,723 |
| control: loud followers | -9.4 % | +310.1 % | -77.9 % | 95.6 % | +0.41 | 308 | 19,611 |
| control: calmest coins | +767.2 % | +514.5 % | +41.1 % | 66.6 % | +0.90 | 238 | 24,923 |
| control: all twelve | +143.0 % | +272.7 % | -34.8 % | 73.7 % | +0.56 | 161 | 2,616 |
| rule at double cost | +990.6 % | +432.8 % | +104.7 % | 67.1 % | +0.97 | 250 | 54,969 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

All marks pass:

- PASS 1 ends ahead after costs: +1021.4 %
- PASS 2 better Sharpe than the loud followers: +0.98 vs +0.41
- PASS 3 earns more than the loud followers: +1021.4 % vs -9.4 %
- PASS 4 better Sharpe than the calmest coins: +0.98 vs +0.90
- PASS 5 better Sharpe than all twelve coins: +0.98 vs +0.56
- PASS 6 smaller deepest fall than all twelve coins: 66.9 % vs 73.7 %
- PASS 7 still ahead at double cost: +990.6 %

What I take from it:

- The loud side is the clear part. It did fine until 2023 and then lost 77.9 %. In all it fell 95.6 % from its top. Staying away from it was worth more
  than anything else here.
- Following little was only a bit better than being calm, a Sharpe of 0.98 against 0.90. Before 2024 the calm coins were ahead. Much of this rule is a
  preference for calm coins under another name.
- XRP earned 664,377 USDT and TRX 451,583 of a total of about 1,021,000, and ETH lost 430,758. A handful of months decided it.
- It is a close relative of our entry sireadell-least-wobble, which also passes and also lived on TRX. I wrote both before running either, but they are one finding and not
  two. I have run more than a dozen ideas on these coins, so some would pass by luck.

Looked at afterwards, so not part of the marks: starting 7, 14 and 21 days later (`seed` 8, 15 and 22 in `backtest.json`) it made +817.8 %, +706.1 % and
+883.0 %, with Sharpe ratios from 0.88 to 0.94.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 5,057.77, which counts dollars only and leaves out the coins still held, `totalCommissions`
27,722.58 and `maxDrawdownPercent` 66.90. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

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
