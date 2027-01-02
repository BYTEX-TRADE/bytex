# Moonstruck

**Result: the entry FAILS, with 3 of 7 pass marks met. From 2021 to November 2026 the half of the month around the new moon made +6.6 % after costs, the half around the
full moon +13.8 %, and holding all the time +82.5 %. The moon did nothing for these coins.**

This sounds like a joke and it has a serious paper behind it. Yuan, Zheng and Zhu (2006) looked at shares in 48 countries and found that they earned more in the
days around a new moon than around a full moon, by 3 to 5 % a year. Their guess is mood: people sleep worse and feel gloomier at a full moon.

Coins are traded by people, at night, all over the world. If the moon moves any market it should be this one. And if it doesn't, then this entry shows how good a
rule with nothing behind it can look.

## Rule

The phase comes from one known new moon (6 January 2000, 18:14 UTC) and the average lunar month of 29.530588853 days. That is right to
within about 17 hours.

At the daily close: in the half of the month around the new moon, hold BTC and ETH in equal parts. In the half around the full moon, hold dollars.

## Test, fixed before the first run

Binance spot, daily candles, for BTC and ETH, the two largest coins. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. `result.json` stamps such a fill with the end of that day. Sales go
first, and purchases that need their money follow one day later. Changes below 2 % of the account are left out, unless a coin is sold
entirely, and so are orders below 10 USDT.

While it holds the two coins, they go back to equal parts at the close of every Tuesday. Days are UTC. The part a coin gets is a part of 98 % of the account, and purchases use at most 98 % of the dollars at
hand. The rest stays in dollars, so that a higher opening price can't leave an order unpaid.

These coins and years are not new to me. I have run other ideas on them (see my other entries), so a pass here could partly be luck.

| Run | What it does |
| --- | --- |
| rule | holds both coins in the half of the lunar month around the new moon |
| full | holds both in the other half, around the full moon |
| growing | holds both from new moon to full moon |
| everything | holds both in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the full moon half.
3. It earns more than the full moon half in both halves.
4. It earns more than the growing half.
5. It has a better Sharpe than holding all the time.
6. It has a smaller deepest fall than holding all the time.
7. It is still ahead at double cost.

The two halves are held for the same time at the same cost. The growing half is there as a check. Nobody claims anything about it, so a large result
there shows how much chance alone can do.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: around the new moon | +6.6 % | +83.0 % | -41.8 % | 60.3 % | +0.23 | 323 | 32,863 |
| control: around the full moon | +13.8 % | -24.2 % | +50.1 % | 76.8 % | +0.28 | 331 | 24,410 |
| control: while it grows | -67.8 % | -73.8 % | +22.6 % | 85.3 % | -0.19 | 324 | 8,301 |
| control: all the time | +82.5 % | +70.6 % | +7.0 % | 75.7 % | +0.47 | 131 | 1,224 |
| rule at double cost | -14.3 % | +64.1 % | -47.8 % | 63.8 % | +0.15 | 326 | 58,939 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 4 of 7 marks not met:

- PASS 1 ends ahead after costs: +6.6 %
- FAIL 2 earns more than the full moon half: +6.6 % vs +13.8 %
- FAIL 3 earns more than the full moon half in both halves: +83.0 % vs -24.2 %; -41.8 % vs +50.1 %
- PASS 4 earns more than the growing half: +6.6 % vs -67.8 %
- FAIL 5 better Sharpe than holding all the time: +0.23 vs +0.47
- PASS 6 smaller deepest fall than holding all the time: 60.3 % vs 75.7 %
- FAIL 7 still ahead at double cost: -14.3 %

What I take from it:

- Until the end of 2023 it looked wonderful: +83.0 % around the new moon and -24.2 % around the full moon. Since then it is -41.8 % against +50.1 %. Three good years in a row
  were luck.
- The growing half, which nobody claims anything about, lost 67.8 %. So differences this large come from nothing at all. I'd keep that figure in mind when
  any calendar rule shows a good backtest, mine included.
- Changing over twice a month cost 32,863 USDT. At double cost the rule loses money.
- One correction after the runs: the first commit says the phase is right within about 15 hours, and its own test fails on the eclipse of
  8 November 2022, where it is 16.6 hours off. The text and the test now say 17. The rule and the results did not change.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 106,560.94, which counts dollars only and leaves out the coins still held, `totalCommissions`
32,862.62 and `maxDrawdownPercent` 60.35. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

Our #4137 and #7609 look at hours and weekdays, and some entries trade by sessions. I found none that uses the moon.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-moonstruck/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-moonstruck/strategy -c Release -o ./data/moonstruck/plugins
python examples/community/sireadell-moonstruck/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-full.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-growing.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/moonstruck/plugins backtest --config examples/community/sireadell-moonstruck/evidence/run-double-cost.json
python examples/community/sireadell-moonstruck/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
