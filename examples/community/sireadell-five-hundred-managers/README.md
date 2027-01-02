# Five hundred managers

**Result: the entry FAILS, with 4 of 7 pass marks met. From 2021 to November 2026 it made +180.0 % after costs, ahead of BTC (+102.9 %). But
giving every manager an equal say for ever made +186.9 %. Paying managers for past earnings added nothing.**

Hire 500 managers. Each one picks a fixed mix of twelve coins on the first day and never changes it. Then give them money in
proportion to what they have earned. You never have to know who is good. This is Thomas Cover's universal portfolio (1991), and it
comes with a proof: day by day, before costs, this account earns exactly the average of all 500. If a few managers do enormously
well, the average follows them.

## Rule

1. Draw 500 mixes of the twelve coins, spread evenly over all ways to split one dollar. The seed is fixed.
2. Work out what each mix would have earned since 1 January 2020, reset to its shares every day, without costs.
3. Once a week, hold the average of the 500 mixes, each weighted by its earnings so far.

All the money is in coins all the time. The rule never goes to dollars, so a falling market takes it down.

**What the proof does not say.** The gap to the best manager shrinks only over very long times when there are twelve coins, and trading
once a week with fees breaks the exact identity. A test in this folder checks the identity itself, day by day and without costs.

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
| rule | holds the average mix of 500 managers, weighted by what each has earned |
| winner | copies the single manager who has earned the most so far |
| everything | holds the plain average of the 500 mixes, close to one twelfth each |
| other-managers | the rule with another draw of managers |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than equal say.
3. It earns more than equal say in both halves.
4. It has a better Sharpe than equal say.
5. It has a smaller deepest fall than the best manager.
6. It has a better Sharpe than the best manager.
7. It is still ahead at double cost.

Equal say is the one to beat: if past earnings tell nothing about the future, weighting by them is wasted work.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | Fills | Fees, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rule: say grows with earnings | +180.0 % | +323.0 % | -33.8 % | 73.0 % | +0.60 | 190 | 3,253 |
| control: only the best manager | +171.2 % | +381.1 % | -43.6 % | 75.9 % | +0.59 | 529 | 15,897 |
| control: equal say for ever | +186.9 % | +320.1 % | -31.7 % | 73.1 % | +0.60 | 224 | 3,958 |
| rule with 500 other managers | +178.1 % | +304.8 % | -31.3 % | 72.8 % | +0.60 | 206 | 3,292 |
| rule at double cost | +189.3 % | +322.3 % | -31.5 % | 73.0 % | +0.61 | 200 | 6,781 |
| BTC bought and held | +102.9 % |  |  | 76.6 % | +0.49 |  |  |

The first half is 2021 to 2023. Sharpe is daily, times the square root of 365, with no interest on idle dollars.

The entry fails: 3 of 7 marks not met:

- PASS 1 ends ahead after costs: +180.0 %
- FAIL 2 earns more than equal say: +180.0 % vs +186.9 %
- FAIL 3 earns more than equal say in both halves: +323.0 % vs +320.1 %; -33.8 % vs -31.7 %
- FAIL 4 better Sharpe than equal say: +0.60 vs +0.60
- PASS 5 smaller deepest fall than the best manager: 73.0 % vs 75.9 %
- PASS 6 better Sharpe than the best manager: +0.60 vs +0.59
- PASS 7 still ahead at double cost: +189.3 %

What I take from it:

- With twelve coins the 500 mixes look alike, so the weights barely matter. The rule and the equal say end seven points apart.
- That gap is noise. The rule at double cost ended *higher* than at normal cost (+189.3 %), because changes below 2 % of the account are left
  out and a slightly smaller account skips different trades. Any two runs here that differ by ten points should be read as equal.
- Following only the best manager fell deepest and lost most after 2023. Spreading did protect a little.
- The money is always in coins. The deepest fall was 73 %, and the second half lost a third.

`result.json` is the engine's own export of the rule's run. It starts with 100,000 USDT on 1 January 2020 and waits until the test begins.
It shows `endingBalance` 23,928.58, which counts dollars only and leaves out the coins still held, `totalCommissions`
3,252.91 and `maxDrawdownPercent` 73.01. The returns above come from the engine's daily account curve, coins
at their last price. `score.py` also rebuilds each account from the fills alone, and the two agree.

## Nearest entries

I found no entry that uses a universal portfolio or weights many fixed mixes by their wealth. #7582, also mine, keeps one fixed basket.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-five-hundred-managers/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-five-hundred-managers/strategy -c Release -o ./data/five-hundred-managers/plugins
python examples/community/sireadell-five-hundred-managers/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-winner.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-other-managers.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/five-hundred-managers/plugins backtest --config examples/community/sireadell-five-hundred-managers/evidence/run-double-cost.json
python examples/community/sireadell-five-hundred-managers/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
