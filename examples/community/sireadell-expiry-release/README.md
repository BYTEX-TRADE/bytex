# Expiry release

**Result: the entry FAILS, with 5 of 7 pass marks met. From 2021 to November 2026 the week after expiry made +61.7 % after costs and the week before it lost 53.2 %. But the
week after that, which has nothing to do with expiry, made +89.7 %, and holding every week made +147.5 %.**

On the last Friday of each month, at 08:00 UTC, the monthly options on Bitcoin and Ether expire. Traders like to say that the price is held in place
before that day, because the firms that sold the options keep buying dips and selling rises to cover themselves. Then the options are gone, the
hands let go, and the price is free to move.

If that is true and the move tends to be up, the week after expiry should be the one to own. It's said often enough. I wanted to see it
counted.

## Rule

At the close of the last Friday of the month, buy BTC and ETH in equal parts. Sell both at the close of the next Friday. Hold dollars for the rest of
the month.

There is no signal and no chart, only the calendar. Options data isn't used, so this can't say whether anything was really held in place.

## Test, fixed before the first run

Binance spot, daily candles, for BTC and ETH, the two coins with a large options market. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

Days are UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds both coins for the seven days after the last Friday of the month |
| before | holds both for the seven days that end on that Friday |
| later | holds both for the seven days that begin a week after that Friday |
| everything | holds both in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the week before.
3. It earns more than the week before in both halves.
4. It earns more than the week that starts later.
5. It has a better Sharpe than holding every week.
6. It has a smaller deepest fall than holding every week.
7. It is still ahead at double cost.

The week before and the week after next are held in exactly the same way. They cost about the same and carry the same kind of risk.

With 71 months, one wild week can decide the result.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: the week after expiry | +61.7 % | +176.8 % | -41.6 % | 58.6 % | +0.43 | 282 | 48,182 |
| control: the week before | -53.2 % | -7.3 % | -49.5 % | 57.4 % | -0.32 | 284 | 15,833 |
| control: a week later | +89.7 % | +43.3 % | +32.4 % | 46.7 % | +0.50 | 284 | 36,236 |
| control: every week | +147.5 % | +129.4 % | +7.9 % | 75.6 % | +0.56 | 140 | 1,754 |
| rule at double cost | +31.4 % | +149.6 % | -47.4 % | 61.9 % | +0.30 | 282 | 87,368 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 2 of 7 marks not met:

- PASS 1 ends ahead after costs: +61.7 %
- PASS 2 earns more than the week before: +61.7 % vs -53.2 %
- PASS 3 earns more than the week before in both halves: +176.8 % vs -7.3 %; -41.6 % vs -49.5 %
- FAIL 4 earns more than the week that starts later: +61.7 % vs +89.7 %
- FAIL 5 better Sharpe than holding every week: +0.43 vs +0.56
- PASS 6 smaller deepest fall than holding every week: 58.6 % vs 75.6 %
- PASS 7 still ahead at double cost: +31.4 %

What I take from it:

- The saying is half right in this data. The week into expiry was bad in both halves, -7.3 % and -49.5 %. Whether options did that, this test can't say.
- The release is the part that isn't there. The week after expiry was no better than the next one, and it lost 41.6 % since 2024.
- Staying out of the bad week only would be the tempting next rule. I've seen its result now, so it would need other coins or other years.
- 282 fills cost 48,182 USDT, because the whole account changes hands twice a month.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 3,005.47, which counts dollars only and leaves out the coins still held, `totalCommissions`
48,182.38 and `maxDrawdownPercent` 58.65. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

#4352 insures coins with options. Our #4137 and #7609 look at hours and weekdays. I found no entry that trades around the day options
expire.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-expiry-release/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-expiry-release/strategy -c Release -o ./data/expiry-release/plugins
python examples/community/sireadell-expiry-release/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-before.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-later.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/expiry-release/plugins backtest --config examples/community/sireadell-expiry-release/evidence/run-double-cost.json
python examples/community/sireadell-expiry-release/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
