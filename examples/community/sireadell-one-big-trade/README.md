# One big trade

**Result: the entry FAILS, with 6 of 7 pass marks met. From 2021 to November 2026 it made +207.0 % after costs against +165.0 % for holding all
twelve, and the weeks it stayed out of lost money. But its deepest fall was 76.9 %, worse than the 73.8 % of just holding. A rule that is meant to
avoid the worst falls did not avoid them.**

Twelve coins look like twelve bets. On some days they are one. When everything moves in step, one piece of bad news hits all of it, and
there is nobody on the other side of the market who isn't hit too. Kritzman, Li, Page and Rigobon (2011) measured this for shares
and houses. They found that most of the worst falls came after the shared part had gone up.

This rule holds the basket while coins still have minds of their own.

## Rule

Once a week, at the daily close:

1. Take the last 60 daily changes of the twelve coins and work out how closely each pair moves together.
2. Work out what part of all that movement is one single shared movement (the largest eigenvalue of the correlations, divided by twelve).
   It would be 8 % for coins with no link and 100 % if they all moved as one.
3. Compare it with the same number on each of the last 180 days. Above more than half of them: go to dollars. Otherwise hold all twelve in
   equal parts.

It says nothing about direction. Coins that all rise in step count as one trade too.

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
| rule | holds all twelve while their shared movement is at or below its middle value |
| loud | the same with the average variance of the coins instead |
| opposite | holds all twelve while their shared movement is above its middle value |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than its opposite.
3. It earns more than its opposite in both halves.
4. It earns more than leaving when loud.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The opposite control holds the same basket on exactly the other weeks. If the idea is right, those weeks should be the bad ones. The loud
control checks that the shared part isn't just volatility again.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: out when all move as one | +207.0 % | +178.2 % | +10.4 % | 76.9 % | +0.63 | 588 | 20,342 |
| control: out when loud | +10.6 % | +22.8 % | -9.9 % | 68.7 % | +0.27 | 368 | 4,464 |
| control: in when all move as one | -26.7 % | +23.5 % | -40.6 % | 63.8 % | +0.11 | 541 | 7,480 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +188.9 % | +167.4 % | +8.0 % | 77.3 % | +0.61 | 588 | 39,425 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 1 of 7 marks not met:

- PASS 1 ends ahead after costs: +207.0 %
- PASS 2 earns more than its opposite: +207.0 % vs -26.7 %
- PASS 3 earns more than its opposite in both halves: +178.2 % vs +23.5 %; +10.4 % vs -40.6 %
- PASS 4 earns more than leaving when loud: +207.0 % vs +10.6 %
- PASS 5 better Sharpe than all twelve coins: +0.63 vs +0.59
- FAIL 6 smaller deepest fall than all twelve coins: 76.9 % vs 73.8 %
- PASS 7 still ahead at double cost: +188.9 %

What I take from it:

- The split itself was real in this data. Held only while coins moved as one, the same basket lost 26.7 %. Held in the other weeks it made
  +207.0 %, and it was ahead in both halves.
- It wasn't volatility in another coat. Leaving when coins were loud made only +10.6 %.
- The promise in the paper was about falls, and that failed. Falls also happen while coins still seem to have minds of their own. They then fall
  into step during the fall, and a 60 day window sees it late.
- It was in dollars about half the time and still fell that far.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 307,029.63, which counts dollars only and leaves out the coins still held, `totalCommissions`
20,342.08 and `maxDrawdownPercent` 76.87. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

#3083 lets a rotation trade only while three coins spread far enough apart. Many entries step aside when volatility is high, which is the loud control here. I
found none that measures the one shared movement behind all coins.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-one-big-trade/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-one-big-trade/strategy -c Release -o ./data/one-big-trade/plugins
python examples/community/sireadell-one-big-trade/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-loud.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-opposite.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/one-big-trade/plugins backtest --config examples/community/sireadell-one-big-trade/evidence/run-double-cost.json
python examples/community/sireadell-one-big-trade/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
