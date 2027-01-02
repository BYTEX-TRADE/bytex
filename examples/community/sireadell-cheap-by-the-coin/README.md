# Cheap by the coin

**Result: the entry FAILS, with 6 of 7 pass marks met. From 2021 to November 2026 it made +245.3 % after costs against +143.0 % for holding all twelve.
But that is +984.2 % until the end of 2023 and -68.2 % since. The dear coins made money in both halves. The deepest fall was 87.1 %.**

"It's only two cents, it just has to reach a dollar." The price of one coin says nothing about what a project is worth, because it depends on how many
coins there are. People fall for it anyway. Birru and Wang (2016) showed that investors expect far too much from shares with a low price
tag, and that it doesn't come true.

So low tags should be overpriced and do badly. But in crypto the crowd that believes in them may be large enough to be right for a while. This
rule takes the crowd's side and finds out.

## Rule

Every 28 days, at the daily close: hold the four of twelve coins with the lowest price for one coin in USDT, a quarter of the account each.

That is all. It uses no history, no volume and no chart.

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
| rule | holds the four coins with the lowest price for one coin |
| dear | holds the four coins with the highest price for one coin |
| first | holds the four coins that were cheapest on 1 January 2020, for good |
| everything | holds all twelve in equal parts, reset every 28 days |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the dear coins.
3. It earns more than the dear coins in both halves.
4. It earns more than the coins that were cheap on day one.
5. It earns more than all twelve coins.
6. It has a better Sharpe than all twelve coins.
7. It is still ahead at double cost.

The ranking moves slowly, so the rule could simply be four lucky coins. The control that buys the cheapest four of the first day and never
changes its mind shows how much of the result that explains.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: cheap by the coin | +245.3 % | +984.2 % | -68.2 % | 87.1 % | +0.66 | 208 | 17,493 |
| control: dear by the coin | +174.0 % | +139.6 % | +14.4 % | 74.8 % | +0.59 | 118 | 1,762 |
| control: cheap on day one | +217.2 % | +761.4 % | -63.2 % | 82.8 % | +0.64 | 196 | 8,058 |
| control: all twelve | +143.0 % | +272.7 % | -34.8 % | 73.7 % | +0.56 | 161 | 2,616 |
| rule at double cost | +241.7 % | +972.6 % | -68.1 % | 87.0 % | +0.65 | 209 | 34,700 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 1 of 7 marks not met:

- PASS 1 ends ahead after costs: +245.3 %
- PASS 2 earns more than the dear coins: +245.3 % vs +174.0 %
- FAIL 3 earns more than the dear coins in both halves: +984.2 % vs +139.6 %; -68.2 % vs +14.4 %
- PASS 4 earns more than the coins that were cheap on day one: +245.3 % vs +217.2 %
- PASS 5 earns more than all twelve coins: +245.3 % vs +143.0 %
- PASS 6 better Sharpe than all twelve coins: +0.66 vs +0.56
- PASS 7 still ahead at double cost: +241.7 %

What I take from it:

- The crowd that likes low price tags was right for one boom, and then very wrong. That fits the paper better than it fits my rule.
- The four coins that were cheap on the first day made +217.2 % without ever being changed. So most of the result is which coins these were, and not the
  rule.
- MATIC and TRX earned 931,603 USDT between them. VET and EOS lost 838,194.
- EOS only got in in January 2025, at 0.82 USDT, when XRP had become too dear for the list. It had cost several times that in 2021. A low price tag is often just a coin that has
  done badly.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 12,017.34, which counts dollars only and leaves out the coins still held, `totalCommissions`
17,492.97 and `maxDrawdownPercent` 87.06. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

I found no entry that uses the price of one coin as a signal. Our #387 uses round prices, which is about where orders gather and not about which coin
looks cheap.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-cheap-by-the-coin/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-cheap-by-the-coin/strategy -c Release -o ./data/cheap-by-the-coin/plugins
python examples/community/sireadell-cheap-by-the-coin/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-dear.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-first.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/cheap-by-the-coin/plugins backtest --config examples/community/sireadell-cheap-by-the-coin/evidence/run-double-cost.json
python examples/community/sireadell-cheap-by-the-coin/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
