# Who leads

**Result: the entry FAILS, with 3 of 7 pass marks met. From 2021 to November 2026 it made +13.8 % after costs. Listening to the leaders beat
listening to everybody (-32.2 %) and to BTC alone (-29.1 %), but holding all twelve coins without any timing made +165.0 %.**

Google once ranked web pages by a simple thought: a page matters when pages that matter link to it. I do the same with coins. Coin A
"links" to coin B when A tends to do today what B did yesterday. A coin ranks high when many coins follow it, and higher still when
its followers are followed too. Then the question: does it help to listen to the leaders and not to the crowd?

## Rule

Once a week, at the daily close:

1. Over the last 90 days, correlate each coin's daily change with every other coin's change of the day before. Below zero counts as zero.
2. Run PageRank over those links with the usual damping of 0.85. The ranks add up to one.
3. Take the change of each coin over the last 7 days and average it, weighted by rank.
4. Above zero: hold all twelve coins in equal parts. Otherwise hold dollars.

The rank decides only when to be in, never which coin to hold. So every control below holds the same things and differs in timing alone.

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
| rule | holds all twelve when the last week of the coins, weighted by rank, is up, else dollars |
| average | the same with equal weights |
| btc-decides | the same with BTC's last week alone |
| everything | holds all twelve in equal parts all the time |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the plain average.
3. It earns more than the plain average in both halves.
4. It earns more than BTC alone deciding.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: the leaders decide | +13.8 % | +216.6 % | -64.0 % | 78.2 % | +0.29 | 2033 | 62,382 |
| control: all have the same say | -32.2 % | +221.6 % | -78.9 % | 87.2 % | +0.11 | 2083 | 56,835 |
| control: BTC decides | -29.1 % | +144.6 % | -71.0 % | 81.9 % | +0.11 | 1886 | 36,613 |
| control: all twelve, always | +165.0 % | +294.2 % | -32.8 % | 73.8 % | +0.59 | 230 | 3,693 |
| rule at double cost | -11.3 % | +181.2 % | -68.4 % | 82.6 % | +0.20 | 2032 | 111,507 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 4 of 7 marks not met:

- PASS 1 ends ahead after costs: +13.8 %
- PASS 2 earns more than the plain average: +13.8 % vs -32.2 %
- FAIL 3 earns more than the plain average in both halves: +216.6 % vs +221.6 %; -64.0 % vs -78.9 %
- PASS 4 earns more than BTC alone deciding: +13.8 % vs -29.1 %
- FAIL 5 better Sharpe than all twelve coins: +0.29 vs +0.59
- FAIL 6 smaller deepest fall than all twelve coins: 78.2 % vs 73.8 %
- FAIL 7 still ahead at double cost: -11.3 %

What I take from it:

- The ranking did help the timing: 46 points better than the plain average. All of that lead comes from the second half, where it only
  lost less (-64.0 % against -78.9 %). In the first half the plain average was five points ahead.
- The timing itself is the problem. Going in and out on one week's move cost 62,000 USDT in fees and missed rebounds. No choice of leaders
  repairs that.
- It did not even protect: its deepest fall, 78.2 %, was worse than holding everything.
- At double cost it loses money.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 113,841.32, which counts dollars only and leaves out the coins still held, `totalCommissions`
62,382.39 and `maxDrawdownPercent` 78.15. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

#2404 buys ETH after BTC moved, and #5129 quotes ETH across venues by a lead. Both fix the leader in advance. Here nobody is named: the
ranking finds the leaders and may change them every week. I found no entry that ranks coins as a network.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-who-leads/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-who-leads/strategy -c Release -o ./data/who-leads/plugins
python examples/community/sireadell-who-leads/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-average.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-btc-decides.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/who-leads/plugins backtest --config examples/community/sireadell-who-leads/evidence/run-double-cost.json
python examples/community/sireadell-who-leads/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
