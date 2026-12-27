# There and back

**Status: rules, code and pass marks. Nothing dated 2024 or later has been downloaded for this strategy yet. The results of
2024 to November 2026 will be added below in a later commit, whatever they are.**

Hold half in dollars and half in ten coins. When prices travel and come back, the account comes back with more money, and
this page proves how much: at least 1 % after costs for every time it rebalanced. Nothing is forecast.

**What it is not.** The proved floor moves with prices. It is not a floor in dollars: when all coins fall, the floor falls
too, and a steady fall loses money. When coins only rise, holding them earns more. And the moments at which it trades have
no edge: in 2020 to 2023, trading on random days did as well.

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

**2020 to 2023 was used to design the rule.** Eighteen groups of variants were tried on it. The three numbers of the rule
(half, square root, 1 %) were the first ones tried, but the form of the rule was chosen after seeing others, mainly for
its smaller drawdown.

**2024 to November 2026 is the test.** The rules, the code, the run files and these marks were pushed before any file of that
period was downloaded for this strategy.

Known beforehand: I have used prices of several of these coins up to 2026 in earlier entries, with other rules. And I had
read #3385 by duongnq2798. It reports that rebalancing its 12 coins earned less than holding them in both of its periods, and
that from 2024 to November 2026 the coins it held lost 41.8 % while BTC gained 41.0 %. That speaks against marks 4 and 8.

- **The submitted run**: list of 31 December 2023, 1 January 2024 to 30 November 2026, 100,000 USDT.
- **500 random baskets**: ten of the forty largest coins of the same list, same days (seed 20240101). They run in the tool's
  own replay, which must first equal the Engine on ten of them to within a cent on every day.
- **A second run** from 1 January 2020 to November 2026, with the list of that day. It contains the years of the design.

"Untouched" is the same first purchase, never traded again.

| Mark | Passes when | 2020 to 2023 |
| --- | --- | ---: |
| 1 | maximum drawdown at most 60 % | 49.9 % |
| 2 | maximum drawdown below the untouched basket's | 49.9 against 78.2 % |
| 3 | ln return / drawdown above the untouched basket's. If both lost money, a higher final value | 3.66 against 2.62 |
| 4 | random baskets: higher final value than untouched in at least 55 % | 62.0 % |
| 5 | random baskets: lower drawdown than untouched in at least 70 % | 100 % |
| 6 | without the coin that rose most, a higher final value than untouched | +370 against +364 % |
| 7 | costs at most 3 % of the harvest | 0.9 % |
| 8 | ends above its start | yes |

Marks 2, 4 and 8 are the most likely to fail: every development window contained the boom of 2021. The proof is checked
too, but it is no evidence for the strategy, since it cannot fail unless the code is wrong.

Controls: untouched, only dollars against coins (`drift`), equal shares (`equal`), every 30 days (`monthly`), Bitcoin alone under
the same rule (`btc`) and held, 100 runs on random days, 200 with the days in random order, the untouched basket at the same average part
in coins, costs of 2 and 5 times, 5 and 20 coins, and each coin left out once.

## Results

Not run yet.

### 2020 to 2023, the years of the design

By the Engine, list of 1 January 2020 (BTC ETH BNB XRP EOS LTC TRX LINK MATIC VET):

| | Return | Maximum drawdown |
| --- | ---: | ---: |
| **There and back** | **+520.5 %** | **49.9 %** |
| Untouched | +674.6 % | 78.2 % |
| BTC, bought and held | +486.8 % | 76.6 % |
| The same number of rebalances on random days, median of 100 | +530.5 % | |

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

## Where it comes from

That rebalancing earns from swings is old: Claude Shannon showed it with half cash and half a stock, a story told by William
Poundstone in *Fortune's Formula* (2005). Robert Fernholz put it in general form in *Stochastic Portfolio Theory* (2002), and
Soumik Pal and Ting-Kam Leonard Wong gave the version in steps in *The geometry of relative arbitrage* (2016). The loss of
pools is from Jason Milionis, Ciamac Moallemi, Tim Roughgarden and Anthony Lee Zhang, *Automated Market Making and
Loss-Versus-Rebalancing* (2022). What is added here is the rule that trades only when a stated harvest is in hand, the
statement that follows for the whole run, and a check of both on every day.
