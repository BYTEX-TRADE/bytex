# Underwater

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 it made +321.2 % after costs with a deepest fall of 59.1 %,
against +165.0 % and 73.8 % for holding all twelve. But the same rule with a plain average by time made +351.0 %. Looking at who bought
when added nothing.**

People hate to sell at a loss. So when a coin trades below what most holders paid, every rise meets sellers who finally get out even. When
it trades above, that wall is gone. Grinblatt and Han (2005) found this in shares. This rule holds a coin only while its crowd is in
profit.

Nobody publishes what holders paid. But if twice the usual number of coins changes hands today, about twice the usual number of people now
own it at today's price. That is enough to keep an estimate.

## Rule

For each coin keep one number, the average price paid. It starts at the first close in the data. Every day:

1. Coins traded today, divided by coins traded in the last 100 days, is the part of holders that is new. It is never above one.
2. Move the average towards today's typical price, (high + low + close) / 3, by that part.

Once a week, at the daily close: the price is above the average, hold the coin with one twelfth of the account. Below it, that twelfth
stays in dollars.

The 100 days are an assumption. Nobody knows how fast holders are really replaced, coins moved off the exchange are not seen, and some
volume is the same coins going round.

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
| rule | holds each coin whose price is above what its holders paid |
| clock | the same, with an average that replaces one hundredth a day whatever the volume |
| losing | holds each coin whose price is below what its holders paid |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the average by time.
3. It earns more than the average by time in both halves.
4. It earns more than the coins with losing holders.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The control by time is the one to beat. It is a plain slow average of the same length. If the rule does not beat it, the volume adds
nothing and this is a moving average with a story.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: holders in profit | +321.2 % | +299.5 % | +5.4 % | 59.1 % | +0.77 | 465 | 18,714 |
| control: average by time | +351.0 % | +316.4 % | +8.3 % | 60.0 % | +0.77 | 469 | 19,164 |
| control: holders losing | -28.1 % | +6.6 % | -32.6 % | 61.5 % | +0.08 | 412 | 5,225 |
| control: all twelve | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | +302.5 % | +290.1 % | +3.2 % | 59.7 % | +0.75 | 465 | 36,558 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +321.2 %
- FAIL 2 earns more than the average by time: +321.2 % vs +351.0 %
- FAIL 3 earns more than the average by time in both halves: +299.5 % vs +316.4 %; +5.4 % vs +8.3 %
- PASS 4 earns more than the coins with losing holders: +321.2 % vs -28.1 %
- PASS 5 better Sharpe than all twelve coins: +0.77 vs +0.59
- PASS 6 smaller deepest fall than all twelve coins: 59.1 % vs 73.8 %
- PASS 7 still ahead at double cost: +302.5 %

What I take from it:

- This is a slow trend rule, and the slow trend did the work. It stepped aside in the long falls and stayed above water in the second half
  (+5.4 %) while holding all twelve lost a third.
- The volume, which was the whole idea, did not help. In both halves the average that ignores it was a little better. The marks were set so
  that this counts as a failure, and it does.
- Coins whose holders were losing did badly (-28.1 %), which fits the story, but it fits any trend rule as well.
- The deepest fall was still 59.1 %.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 421,177.12, which counts dollars only and leaves out the coins still held, `totalCommissions`
18,714.17 and `maxDrawdownPercent` 59.06. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Many entries use a moving average, and some a volume-weighted one over a session or a fixed window. I found none that lets volume decide
how fast old prices are forgotten, or that reads the result as the crowd's profit.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-underwater/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-underwater/strategy -c Release -o ./data/underwater/plugins
python examples/community/sireadell-underwater/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-clock.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-losing.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-double-cost.json
python examples/community/sireadell-underwater/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
