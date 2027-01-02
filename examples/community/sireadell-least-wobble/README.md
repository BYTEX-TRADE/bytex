# Least wobble

**Result: all 7 pass marks are met. From 2021 to November 2026 it made +787.1 % after costs with a Sharpe of 0.93, against +143.0 % and 0.56
for holding all twelve. But one coin did most of it: TRX was 46 % of the account on average and earned 71 % of the profit. The deepest fall
was 63.6 %. Of the first ten ideas I ran on these coins two passed, so some luck is likely.**

Nobody can say which coin will rise. How much coins swing, and which ones swing together, changes much more slowly. Markowitz (1952)
showed how to turn that into the one mix that moves least as a whole. In shares that mix has often earned about as much as the market
with far less risk (Clarke, de Silva and Thorley, 2006). I wanted to know if it holds for coins, where nearly everything follows Bitcoin.

The rule has no view on direction. It never looks at whether a coin went up or down.

## Rule

Every 28 days, at the daily close:

1. Take the last 120 daily changes of the twelve coins and work out how much each one swings and how much each pair swings together.
2. Find the shares, none below zero and adding up to one, whose mix would have swung least over those days.
3. Hold that mix.

Most coins usually get nothing. A coin gets money for being calm, or for going its own way.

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
| rule | holds the mix that would have moved least over the last 120 days |
| alone | gives each coin a part by one over its own variance, blind to which coins move together |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It swings less than all twelve coins.
3. It swings less than the calm coins alone.
4. It has a better Sharpe than all twelve coins.
5. It has a better Sharpe than the calm coins alone.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The second control is the one to beat. It also prefers calm coins but ignores which ones move together. If the rule is no calmer than
that, the whole calculation was for nothing.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: calmest mix | +787.1 % | +173.9 % | +223.9 % | 63.6 % | +0.93 | 284 | 16,785 |
| control: calm coins alone | +407.8 % | +301.4 % | +26.5 % | 69.9 % | +0.76 | 339 | 7,860 |
| control: all twelve | +143.0 % | +272.7 % | -34.8 % | 73.7 % | +0.56 | 161 | 2,616 |
| rule at double cost | +756.2 % | +168.3 % | +219.1 % | 63.9 % | +0.92 | 284 | 32,798 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

All marks pass:

- PASS 1 ends ahead after costs: +787.1 %
- PASS 2 swings less than all twelve coins: 56.0 % vs 68.1 %
- PASS 3 swings less than the calm coins alone: 56.0 % vs 61.9 %
- PASS 4 better Sharpe than all twelve coins: +0.93 vs +0.56
- PASS 5 better Sharpe than the calm coins alone: +0.93 vs +0.76
- PASS 6 smaller deepest fall than all twelve coins: 63.6 % vs 73.7 %
- PASS 7 still ahead at double cost: +756.2 %

What I take from it:

- It did what the calculation promises. It swung less than the same coins chosen for being calm alone, 56.0 % a year against 61.9 %.
- The profit is another matter. The rule doesn't look for it. It held TRX because TRX went its own way, and TRX then rose a lot. Another
  coin that goes its own way could go down.
- On average TRX was 46 % of the account, BTC 34 % and BNB 13 %. ETH, LINK, MATIC and VET got next to nothing.
- "Least wobble" among coins is still a lot. It lost 63.6 % from top to bottom.

Looked at afterwards, so not part of the marks: the same rule starting 7, 14 and 21 days later (`seed` 8, 15 and 22 in `backtest.json`) made
+1,153.7 %, +1,231.4 % and +1,992.4 %, with Sharpe ratios from 1.01 to 1.13. The day isn't what made it work. How far apart those returns
are shows how little any one of them means.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 26,236.59, which counts dollars only and leaves out the coins still held, `totalCommissions`
16,785.45 and `maxDrawdownPercent` 63.59. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Several entries size their positions by one over each coin's own volatility (#3436, #3460), which is close to the second control here. I
found none that uses how coins move together to find the calmest mix.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-least-wobble/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-least-wobble/strategy -c Release -o ./data/least-wobble/plugins
python examples/community/sireadell-least-wobble/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-alone.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/least-wobble/plugins backtest --config examples/community/sireadell-least-wobble/evidence/run-double-cost.json
python examples/community/sireadell-least-wobble/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
