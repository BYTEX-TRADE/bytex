# There and back

**Result: from January 2024 to November 2026 the account made +1.9 % after costs, with a maximum drawdown of 37.5 %. The same
basket, bought once and left alone, lost 9.7 % and fell 45.3 %. Seven of eight pass marks were met. Bitcoin alone made +40.8 %.**

Hold half in dollars and half in ten coins. When prices travel and come back, the account comes back with more money, and
this page proves how much: at least 1 % after costs for every time it rebalanced. Nothing is forecast.

**What it is not.** The proved floor moves with prices. It is not a floor in dollars: when all coins fall, the floor falls
too, and a steady fall loses money. In these three years the floor lost 16.3 % and 16 rebalances made up for it, no more.
That is about what idle dollars would have given, with a deep fall on the way. When coins only rise, holding them earns more.
And the moments at which it trades have no edge: trading on random days did as well.

**The small gain hangs on one coin.** MATIC's market ended in September 2024. The main run keeps it at its last price. Followed
into its successor POL, as a holder would have had it, the account ends at **-1.3 %**, and with MATIC worth nothing at **-1.8 %**. In
both cases the untouched basket is still about ten points behind (-11.2 % and -11.6 %).

`10 coins against USDT` on Binance spot, daily candles, no loan, no short.

## The idea in one example

4,000 USDT. 2,000 stay dollars, 1,000 go into each of two coins, both at 100. Costs are left out.

| | First coin | Second coin | Untouched | This account |
| --- | ---: | ---: | ---: | ---: |
| Start | 100 | 100 | 4,000 | 4,000 |
| The first coin goes to 400 | 400 | 100 | 7,000 | 7,000, then it sells back to half dollars |
| It comes back to 100 | 100 | 100 | 4,000 | **5,250** |

Every price is where it began. The untouched account is back where it began too. This one is not.

## The promise

Call `r` a coin's price divided by its first price. The **floor** is the opening balance times the average of `sqrt(r)` over
the coins. A coin that is four times up counts 2, an unchanged one counts 1, a dead one 0. Only today's prices matter, not
the road they took.

> **account >= floor x 1.01 ^ (number of rebalances)**, less the cost of the first purchase

**Proof.** After a rebalance half the account is dollars, and the coins share the other half in proportion to `sqrt(r)`.
Call a coin's share of the coins `w`, and `x` its price change since then.

1. The account has grown by the average of `(1 + x) / 2`, weighted by `w`: half dollars, half coins.
2. The floor has grown by the average of `sqrt(x)`, with the same weights `w`, because `sqrt(r)` is what they are made of.
3. `(1 + x) / 2` is never less than `sqrt(x)`, since `(1 - sqrt(x))^2` is never less than 0.
4. So the account always gains on the floor. What it has gained is the **harvest**, and it cannot be negative.
5. The rule rebalances only when the harvest, less the cost of trading, has reached 1 %. Each one multiplies by 1.01.

No assumption about prices is used. Two things keep a real run a hair away from the proof: orders fill at the open after
the close that decided them, and in whole lots. `check` measures what that does.

What follows from it:

- Prices back where they began: the floor is the opening balance, so the account is ahead by 1 % for each rebalance.
- One of ten coins dies and the others stand still: the floor loses a tenth, however the coin got there. A basket that
  gives every coin the same share buys the dying coin all the way down. That is what the square root is for.
- The untouched basket ends higher only if prices spread so far apart that `(1 + average r) / 2` passes the account. In a one
  way boom they do.

## What a liquidity pool gives away

A pool like those of Uniswap version 2 holds a coin and dollars, always of equal value, and lets anyone trade as long as
coins times dollars stays the same. **Without fees, such a pool is worth exactly the opening balance times `sqrt(r)`.** In
one line: with `x` coins and `y` dollars, `x y = k` and price `p = y / x`, it is worth `y + x p = 2 sqrt(k p)`.

So the floor above is the value of ten such pools, a tenth of the money in each. The shares are the same too: after a
rebalance this account is divided exactly as the ten pools together are. The difference is who trades. The pool waits for
someone who buys from it below the market or sells to it above, and that trader keeps the difference. Milionis, Moallemi,
Roughgarden and Zhang named it *loss versus rebalancing* (2022). This account does the same trades itself, at the
market's price. **The harvest is the money that a pool leaves to those traders.** When the pools are traded at the same
moments as this account, the two are equal at every step, as a share of the money at work. A test checks it.

What it does not mean: real pools charge fees and hand them to their owners. A pool with enough fees can do better than
this. The comparison is with a pool without fees, and says nothing about any real one.

`check` builds the ten pools, moves them to the market once a day, and compares them with the floor on every day.

## Rules

| Part | Rule | Why |
| --- | --- | --- |
| Coins | the 10 with the largest USDT volume in the 92 days before the start, listed for 90 days or more. Never changed afterwards | known on that day. The proof is about a fixed list |
| Left out | dollars and other currencies, gold, wrapped and leveraged tokens | they do not travel on their own |
| Start | half in USDT, a twentieth in each coin | |
| Every day, at 00:00 UTC | work out the harvest since the last rebalance and the cost of the trade that would restore the shares | |
| Rebalance when | `(1 + harvest) x (1 - cost) >= 1.01` | the promise. 1 % was the first value tried |
| Then | half dollars, coins in proportion to `sqrt(r)`. Orders fill at the next open, sales first | |
| Cost | 0.15 % of every fill: 0.10 % fee and 0.05 % for slippage, charged as one fee | |
| Orders under 10 USDT | not sent | exchanges refuse them |
| A market that ends | two whole days without a candle, then the coin is kept at its last price and no longer traded | see below |

**Risk limits.** Half the account is dollars after each rebalance. No loan and no short, so nothing can be liquidated. At
most one rebalance a day, and no order above a tenth of the day's volume. There is no stop loss: selling after a fall would
break the promise. The limit is the dollar half, and it does not prevent large losses.

**Markets that end.** The archive has no announcements, so the rule cannot sell before one. The main runs keep such a coin
at its last price. The same runs are repeated with the coin falling to its smallest price on the next day, which is close to
nothing. Known beforehand: MATIC is on the list of 2024 and was replaced by POL, one for one, in September 2024. A third
version follows it into POL.

## How it is judged

**2020 to 2023 was used to design the rule.** Every variant tried on it is in `evidence/trials.md`. The three numbers of the rule
(half, square root, 1 %) were the first ones tried, but the form of the rule was chosen after seeing others, mainly for
its smaller drawdown.

**2024 to November 2026 was run once, after the rules were pushed.** The rules, the code, the run files and these marks are in
[commit 2528592](https://github.com/Sireadell/bytex/tree/25285927dba44725cb5b888bfb1a8df3f3bf2cf5/examples/community/sireadell-there-and-back),
pushed before any file of that period was downloaded for this strategy. Nothing in them was changed afterwards. One fault in
the tool was repaired later, see `CHANGES.md`.

Known beforehand: I have used prices of several of these coins up to 2026 in earlier entries, with other rules. And I had
read #3385 by duongnq2798. It reports that rebalancing its 12 coins earned less than holding them in both of its periods, and
that from 2024 to November 2026 the coins it held lost 41.8 % while BTC gained 41.0 %. That speaks against marks 4 and 8.

- **The submitted run**: list of 31 December 2023, 1 January 2024 to 30 November 2026, 100,000 USDT.
- **500 random baskets**: ten of the forty largest coins of the same list, same days (seed 20240101). They run in the tool's
  own replay, which must first equal the Engine on ten of them to within a cent on every day.
- **A second run** from 1 January 2020 to November 2026, with the list of that day. It contains the years of the design.

"Untouched" is the same first purchase, never traded again.

| Mark | Passes when | 2020 to 2023 | **2024 to November 2026** |
| --- | --- | ---: | --- |
| 1 | maximum drawdown at most 60 % | 49.9 % | met: 37.5 % |
| 2 | maximum drawdown below the untouched basket's | 49.9 against 78.2 % | met: 37.5 against 45.3 % |
| 3 | ln return / drawdown above the untouched basket's. If both lost money, a higher final value | 3.66 against 2.62 | met: 0.05 against -0.22 |
| 4 | random baskets: higher final value than untouched in at least 55 % | 62.0 % | met: 73.2 % |
| 5 | random baskets: lower drawdown than untouched in at least 70 % | 100 % | **not met: 63.0 %** |
| 6 | without the coin that rose most, a higher final value than untouched | +370 against +364 % | met: -4.6 against -15.1 %, without BNB |
| 7 | costs at most 3 % of the harvest | 0.9 % | met: 1.2 % |
| 8 | ends above its start | yes | met: +1.9 %. **Not with MATIC followed into POL (-1.3 %) or worth nothing (-1.8 %)** |

Before the run I named marks 2, 4 and 8 as the most likely to fail. It was 5: in a long fall the rule keeps buying back to
half, and so it often falls as far as the untouched basket. The proof is checked too, but it is no evidence for the
strategy, since it cannot fail unless the code is wrong.

Controls: untouched, only dollars against coins (`drift`), equal shares (`equal`), every 30 days (`monthly`), Bitcoin alone under
the same rule (`btc`) and held, 100 runs on random days, 200 with the days in random order, the untouched basket at the same average part
in coins, costs of 2 and 5 times, 5 and 20 coins, and each coin left out once.

## Results

### The test, 1 January 2024 to 30 November 2026

BTC ETH SOL XRP BNB AVAX DOGE LINK MATIC ARB, 100,000 USDT, after costs.

| Run | Return | Maximum drawdown |
| --- | ---: | ---: |
| **There and back** | **+1.91 %** | **37.50 %** |
| Untouched | -9.68 % | 45.32 % |
| Untouched, with the same average part in coins (known only at the end) | -8.58 % | 42.03 % |
| Only dollars against coins | +0.17 % | 38.80 % |
| Equal shares | +0.79 % | 38.86 % |
| Every 30 days | +2.11 % | 37.75 % |
| The same number of rebalances on random days, median of 100 | +2.69 % | |
| Bitcoin and dollars under the same rule | +24.57 % | 30.53 % |
| Bitcoin, bought and held | +40.77 % | 52.97 % |

The rule beat 45 of the 100 runs on random days. **When it trades does not matter. That it goes back to half does.** Any of
the ways to rebalance ended 10 to 12 points above not doing it. The better result with Bitcoin alone comes from Bitcoin.

Where the money came from, in logarithms: floor -0.178 + harvest 0.200 - costs 0.002 = account 0.019. 16 rebalances, 155 fills,
267 USDT of costs. The least that a rebalance banked was 1.038 %.

| Year | There and back | Drawdown | Untouched | Drawdown | Floor | Rebalances |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2024 | +39.4 % | 25.2 % | +39.0 % | 26.6 % | +27.1 % | 7 |
| 2025 | -10.7 % | 26.3 % | -16.2 % | 33.1 % | -16.0 % | 5 |
| 2026 | -18.2 % | 25.1 % | -22.5 % | 29.5 % | -21.6 % | 4 |

The ten liquidity pools without fees would have ended at 83,667 USDT, the floor. Traders who bring them to the market once a day
would have earned 21,572 USDT from them.

### 500 random baskets, same days

| | There and back | Untouched |
| --- | ---: | ---: |
| Median return | -17.1 % | -22.2 % |
| Median maximum drawdown | 48.7 % | 50.2 % |
| Ended above its start | 13.2 % | 1.8 % |

The rule ended higher in 73.2 % of them, and **lost money in 86.8 %**. Five of the forty
markets ended on the way (MATIC, RNDR, BAKE, LOOM, FTM). With those coins worth nothing it ended higher in 59.0 % and fell less in only 49.0 %, so mark 5 would have failed by more. The baskets share
coins and days, so they are nearly one bet and not 500.

### Other versions

| Run | There and back | Drawdown | Untouched | Drawdown |
| --- | ---: | ---: | ---: | ---: |
| MATIC followed into POL | -1.26 % | 39.56 % | -11.24 % | 46.82 % |
| MATIC worth nothing | -1.80 % | 39.13 % | -11.63 % | 45.87 % |
| Costs of 2 times | +1.67 % | 37.53 % | | |
| Costs of 5 times | +0.97 % | 37.61 % | | |
| 5 coins | +29.52 % | 35.70 % | +11.56 % | 47.79 % |
| 20 coins | -20.55 % | 45.73 % | -24.83 % | 46.65 % |

Without one coin, each in turn, it returns between -4.6 % (no BNB) and +11.5 % (no AVAX). The untouched basket
returns 9 to 18 points less each time.

With the days in random order and the same last prices, 200 times, the median is +1.0 %. The real order is above 123 of them.
Most of the harvest comes from how much prices move, and not from a pattern in when.

### From 2020, with the years of the design in it

List of 1 January 2020: BTC ETH BNB XRP EOS LTC TRX LINK MATIC VET.

| | 2020 to 2023 | Drawdown | 2020 to November 2026 | Drawdown |
| --- | ---: | ---: | ---: | ---: |
| **There and back** | **+520.5 %** | **49.9 %** | **+576.5 %** | **49.9 %** |
| Untouched | +674.6 % | 78.2 % | +567.1 % | 78.2 % |
| BTC, bought and held | +486.8 % | 76.6 % | +727.3 % | 76.6 % |
| With EOS and MATIC worth nothing after their end | | | +524.2 % | 49.9 % |
| Untouched, the same | | | +428.1 % | 78.2 % |

In the boom of 2021 it made +234 %, the untouched basket +651 %.

## Checked apart from the Engine

`check` works each run out again from the candles and the settings, without the strategy's code or the Engine's accounts. In
the submitted run all 155 fills are the same and the account is the same on all 1,066 days, with no gap in eight decimals. The
same holds for the 20 other real-data runs in `evidence/results/`. The random baskets run in that replay, and it equals the Engine on the first
ten of them. The floor equals the value of the ten pools on every day.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin, and the tests, which need no data
dotnet build examples/community/sireadell-there-and-back/strategy -c Release -o ./data/there-and-back/plugins/there-and-back
dotnet test examples/community/sireadell-there-and-back/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- binance --list examples/community/sireadell-there-and-back/evidence/ranking-2024-01-01.csv --top 40 --from 2023-12-31 --to 2026-11-30 --out ./data/there-and-back/binance --catalog ./data/there-and-back/catalog-2024

# the submitted run and the untouched basket
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/there-and-back/plugins backtest --config examples/community/sireadell-there-and-back/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/there-and-back/plugins backtest --config examples/community/sireadell-there-and-back/evidence/untouched.json --output ./reports

# the result: fills, and the account's profit in USDT (totalPnl). endingBalance counts only the dollars, not the coins
# expected: 155 fills, totalPnl 1907.99846666, maxDrawdownPercent 37.50

# the replay, the random baskets, the marks, the controls
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- check --config examples/community/sireadell-there-and-back/backtest.json --result reports/sireadell-there-and-back/result.json --catalog ./data/there-and-back/catalog-2024
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- baskets --list examples/community/sireadell-there-and-back/evidence/ranking-2024-01-01.csv --catalog ./data/there-and-back/catalog-2024 --csv ./data/there-and-back/baskets.csv
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- marks --config examples/community/sireadell-there-and-back/backtest.json --rule reports/sireadell-there-and-back/result.json --untouched reports/sireadell-there-and-back-untouched/result.json --catalog ./data/there-and-back/catalog-2024 --baskets ./data/there-and-back/baskets.csv
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- controls --list examples/community/sireadell-there-and-back/evidence/ranking-2024-01-01.csv --catalog ./data/there-and-back/catalog-2024
```

If `data.binance.vision` cannot be reached, add `--base https://s3-ap-northeast-1.amazonaws.com/data.binance.vision`, Binance's
own storage behind it.

The other runs in `evidence/` read these catalogs, made by the same command:

| Catalog | Options that differ |
| --- | --- |
| `catalog-2024-zero` | `--ended zero` |
| `catalog-2024-follow` | `--top 10 --follow MATIC=POL` |
| `catalog-2020` | `--list .../ranking-2020-01-01.csv --top 10 --from 2019-12-31` |
| `catalog-2020-zero` | the same with `--ended zero` |

The rankings can be made again with `rank --symbols .../evidence/symbols.txt --before 2024-01-01 --out <folder> --csv <file>`.
They carry the SHA-256 of every file they were made from.

Without a network connection, `sample` writes made-up data for ten coins that do not exist. It shows that the package works
and says nothing about markets:

```sh
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- sample --catalog ./data/there-and-back/offline
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/there-and-back/plugins backtest --config examples/community/sireadell-there-and-back/evidence/offline.json --output ./reports
dotnet run --project examples/community/sireadell-there-and-back/tool -c Release -- check --config examples/community/sireadell-there-and-back/evidence/offline.json --result reports/sireadell-there-and-back-offline/result.json --catalog ./data/there-and-back/offline
```

## Limits

- One market and less than three years of test, 16 rebalances. A few points in either direction are luck: moving the
  same trades to random days gives between -2.7 % and +11.8 % in nine cases of ten.
- The list holds what was large on the first day. Nothing was left out for what happened later, but the list never
  changes, so a coin that fades stays to the end.
- No announcement of a market's end is in the data. The main runs value such a coin at its last price, which is kind. The
  versions above show what that is worth.
- Slippage is a flat 0.05 %. For 100,000 USDT in these coins no order came near a tenth of a day's volume. For a much
  larger account it would.
- Lot sizes are the finest that each coin's own files show, since the archive keeps no list of past ones.
- USDT is taken to be a dollar, and the half that is idle earns nothing. An exchange can fail with all of it.
- A 37 % drawdown is large for an account that is half dollars.

## Where it comes from

That rebalancing earns from swings is old: Claude Shannon showed it with half cash and half a stock, a story told by William
Poundstone in *Fortune's Formula* (2005). Robert Fernholz put it in general form in *Stochastic Portfolio Theory* (2002), and
Soumik Pal and Ting-Kam Leonard Wong gave the version in steps in *The geometry of relative arbitrage* (2016). The loss of
pools is from Jason Milionis, Ciamac Moallemi, Tim Roughgarden and Anthony Lee Zhang, *Automated Market Making and
Loss-Versus-Rebalancing* (2022). What is added here is the rule that trades only when a stated harvest is in hand, the
statement that follows for the whole run, and a check of both on every day.

Nearest here is #3385, which asks whether rebalancing earns a premium on coins sized by volatility, and finds none. This entry
uses no volatility and no trend, keeps one list, and starts from the proof. In its test period rebalancing did better
than holding, and on the list of 2020 it did worse in the design years, so the two do not contradict each other.

## Files

| File | What it is |
| --- | --- |
| `strategy/Basket.cs` | the rule and the floor, in decimal, without an exchange |
| `strategy/BasketStrategy.cs` | candles in, orders out, save and restart |
| `tool/` | importer, ranking, replay, pools, random baskets, controls, marks, made-up data |
| `tests/` | 47 tests: the example above by hand, the proof on extreme prices, the pools, runs through the Engine, markets that end, restarts |
| `backtest.json`, `result.json` | the submitted run |
| `evidence/*.json` | the run files of all other versions |
| `evidence/ranking-*.csv`, `symbols.txt` | the coin lists, with the SHA-256 of the files behind them |
| `evidence/trials.md` | every variant tried while designing the rule |
| `evidence/results/` | the output of every run, the marks, the baskets, and a fingerprint of every data series |
| `CHANGES.md` | what changed, and when |
