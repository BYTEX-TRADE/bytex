# Yesterday's news

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 the forgotten coins made +185.6 % after costs and the
crowded ones lost 8.2 %. But the whole lead comes from 2021 to 2023. After that the forgotten half lost more (-52.3 % against -35.0 %), and
its deepest fall was 81.9 %.**

When everybody talks about a coin, most people who wanted it have already bought it. When nobody talks about it, its price may hold no
excitement at all. So this rule holds the coins people have stopped looking at.

I measure attention with money and not with words: the coin's part of all the USDT traded in the twelve coins. If the whole market gets
busier, nobody's part changes. If one coin takes the stage, the others lose their part without doing anything.

## Rule

Every 28 days, at the daily close:

1. For each coin, take its part of the day's trading in USDT (coins traded times the close), averaged over the last 28 days. That is now.
2. Take the same over the 180 days before. That is its habit.
3. Divide now by habit. Hold the six coins with the lowest result in equal parts, for 28 days.

All the money is in coins all the time. There is no stop.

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
| rule | holds the six coins whose part of all trading fell the most against their habit |
| crowded | holds the other six, which gained attention |
| losers | holds the six with the worst price change over the same 28 days |
| everything | holds all twelve in equal parts, reset on the same days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the crowded half.
3. It earns more than the crowded half in both halves.
4. It has a better Sharpe than all twelve coins.
5. It earns more than the losers.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

Coins lose attention when they fall, or when they do nothing. The losers control picks by price alone over the same days, so it shows
whether attention says anything that price does not.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: the forgotten half | +185.6 % | +498.5 % | -52.3 % | 81.9 % | +0.61 | 552 | 42,174 |
| control: the crowded half | -8.2 % | +41.3 % | -35.0 % | 87.0 % | +0.34 | 553 | 12,726 |
| control: the half that fell most | +35.1 % | +119.6 % | -38.5 % | 80.8 % | +0.43 | 819 | 28,518 |
| control: all twelve | +143.0 % | +272.7 % | -34.8 % | 73.7 % | +0.56 | 161 | 2,616 |
| rule at double cost | +163.7 % | +476.1 % | -54.2 % | 82.2 % | +0.59 | 550 | 81,178 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +185.6 %
- PASS 2 earns more than the crowded half: +185.6 % vs -8.2 %
- FAIL 3 earns more than the crowded half in both halves: +498.5 % vs +41.3 %; -52.3 % vs -35.0 %
- PASS 4 better Sharpe than all twelve coins: +0.61 vs +0.56
- PASS 5 earns more than the losers: +185.6 % vs +35.1 %
- FAIL 6 smaller deepest fall than all twelve coins: 81.9 % vs 73.7 %
- PASS 7 still ahead at double cost: +163.7 %

What I take from it:

- Over the whole test the order came out as guessed: forgotten, then all twelve, then crowded. It is not just about buying losers, which
  made +35.1 %.
- I do not trust it, because it did not repeat. In the second half the forgotten coins were the worst of all four groups.
- Six coins swing more than twelve, and this is always fully invested. An 81.9 % fall is not something most people sit through.
- One fixed day in 28 decides. Another starting day gives other figures, and I did not try any.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 10,448.59, which counts dollars only and leaves out the coins still held, `totalCommissions`
42,174.23 and `maxDrawdownPercent` 81.86. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries wait for volume to spike or dry up in one market (#2193 waits for a quiet spell and then a thrust). I found none that
compares a coin's part of all trading with its own habit to choose between coins.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-yesterdays-news/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-yesterdays-news/strategy -c Release -o ./data/yesterdays-news/plugins
python examples/community/sireadell-yesterdays-news/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-crowded.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-losers.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/yesterdays-news/plugins backtest --config examples/community/sireadell-yesterdays-news/evidence/run-double-cost.json
python examples/community/sireadell-yesterdays-news/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
