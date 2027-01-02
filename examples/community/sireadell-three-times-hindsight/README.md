# Three times hindsight

**Result: the submitted run meets all six marks set beforehand: +89.9 % net, 2.4 % maximum drawdown, March 2020 to
November 2026. The same settings on five other coins meet five of six: the drawdown was 7.8 %, against a limit of 4 %.
And when every fill was made 0.05 % dearer, the run on those other coins lost the whole account in one night, in DOGE's
spike of January 2021.** The cause and a remedy, added after seeing this, are under
[The night it lost everything](#the-night-it-lost-everything).

Someone short a perpetual future is paid *funding* a few times a day while buyers are keen, and pays it when they are
not. Hold the coin and short the same number of coins, and the price drops out: what is left is the funding. The question
is when to have that pair on. Every switch costs a fee, and nobody knows what funding does next.

It is the skier's problem. Rent skis every day, or buy them, without knowing how many days you will ski? There is a known
answer that needs no forecast: keep renting until the rent you have paid equals the price of the skis. You then never
spend more than about twice what a person who knew the future would have.

This strategy is that answer for a pair that can be switched on *and* off, again and again. It forecasts nothing. It
switches only when waiting has already cost a round trip of fees. In exchange it comes with a limit that can be proved:

> On any funding history, for any coin, after every single payment: **its cost of deciding is never more than three times
> that of the best schedule chosen with the whole history known** (plus the overshoot of single payments, which is
> counted and shown).

Cost of deciding means switching fees, payments missed while off, and payments made while on. It is not a promise of
profit: if funding dries up, the best schedule earns nothing either.

`BTC ETH BNB XRP ADA` on Binance, spot and perpetual, 1 hour candles, equal legs, no bet on direction.

## Rules

Each coin has a bucket that can hold one round trip of fees, 0.30 % of the position (0.10 % on spot and 0.05 % on the
perpetual, each way). It starts empty and the pair starts off.

| Part | Rule |
| --- | --- |
| Every payment | a rate the short would receive is poured into the bucket, a rate it would pay is taken out. The bucket never holds less than nothing or more than full |
| Bucket full | the pair goes on: buy the coin, short the same number of coins |
| Bucket empty | the pair goes off: both legs are closed |
| Size | 14 % of equity in each coin's spot leg, 70 % if all five are on |
| Orders | sent at the first hourly close at least half an hour after the payment, filled at the next open, both legs at once |
| Upkeep | nothing until a new month begins, and then only if the pair is more than 25 % away from its size |

There is one number in the rule, the fee, and the exchange sets it.

### A worked example

In hundredths of a percent. The bucket is full at 30.

| Payment | Bucket after | Pair after | What it cost | Total cost |
| ---: | ---: | --- | --- | ---: |
| +10 | 10 | off | missed 10 | 10 |
| +10 | 20 | off | missed 10 | 20 |
| -4 | 16 | off | nothing | 20 |
| +16 | 30, and 2 over | **on** | missed 16, fee 15 | 51 |
| +5 | 30 | on | nothing | 51 |
| -20 | 10 | on | paid 20 | 71 |
| -10 | 0 | **off** | paid 10, fee 15 | 96 |
| +3 | 3 | off | missed 3 | 99 |

With hindsight: on at once, off after the fifth payment, 37 in all. 99 is below 3 x 37 + 2.

## Why three

Keep two running totals: the cheapest cost so far of any schedule that ends off, and of any that ends on. A payment that
shorts receive adds to the first, one they make adds to the second, and the two are never more than one switch `d` apart,
because a schedule can always switch. **The bucket is exactly the difference between these two totals.** Full means that
even in hindsight, being on is now a whole switch cheaper.

1. Take one spell off, from empty to full, with `P` poured in and `N` taken out. `P - N = 2d`, so `P` is at least `2d`.
2. The rule pays `P`, then `d` to switch. The two totals together grow by `P + N = 2P - 2d`.
3. `P + d` is at most 1.5 times `2P - 2d` whenever `P` is at least `2d`. A spell on is the same with the signs turned.
4. So the rule never pays more than 1.5 times the growth of both totals together, and since they stay within `d` of each
   other and started `d` apart, that growth is at most twice the smaller one. 1.5 x 2 = 3.

What does not fit into a full or empty bucket is outside this sum. It is the spill, and it is added to the limit openly.
No rule that decides without knowing the future, and without chance, can promise less than three. The tests contain the
enemy that forces it: payments that always go against the present state.

## Risk

| Limit | Setting | Default |
| --- | --- | --- |
| Size of a coin | `slot` | 14 % of equity in spot, the same number of coins short |
| Legs | none | if one fills less, the larger is cut to it at the next close. Less than one lot of the coarser market may remain |
| Brake | `brake`, `brakeDays` | equity 5 % under its best daily close closes every pair for 30 days |
| Growth | `maxSlot` | **off in the judged run.** Added after the results: a pair that outgrows this share of equity is cut back to `slot` at the next close |
| Leverage | venue | spot is paid in full; the perpetual uses a quarter of its value as margin |

What can still go wrong: the perpetual can trade away from the coin for days, which shows as a loss until it closes; an
exchange can fail with both legs on it; and shorts can be closed by the exchange when a coin rises fast if its coins are
not accepted as collateral. The run keeps both legs in one margin account.

## How it is judged

Rules, code and marks were committed locally before any price or funding file was read for this strategy. They were not
published before the run, so a reader has only my word for the order. Rules and marks did not change afterwards.
One version was judged. A second, with a size limit, was written after the results and is judged by nothing. Two other
bucket sizes are printed for information and choose nothing.

What was known beforehand: that funding on large coins is positive more often than not, and that other entries here hold
the same hedged pair with other switching rules. The coins are ones that are still large today, so coins that failed are missing. I had used price data
of some of them, BTC among others, in earlier entries with other rules.

- **Set A**, the submission: BTC, ETH, BNB, XRP, ADA, from March 2020 to November 2026.
- **Set B**, five other coins with nothing changed: SOL, LTC, DOGE, LINK, DOT, from October 2020 to November 2026. It
  is the test on data the rule was not submitted on, with the same marks.

Controls. Same code, sizes, hours and fees, one setting changed:

- `forecast`: on when the last 28 days of funding would repay a round trip, off when they add up to less than nothing.
- `alwaysOn`: on from the first hour.
- `sign`: on after a payment received, off after a payment made.
- `coinOnly`: the coin without the hedge, bought once and held.
- Placebo: the rule's own schedule, shifted in time by a random number of payments, 1,000 times (seed 20260101).

| Mark | Passes when | Set A | Set B |
| --- | --- | --- | --- |
| 1. The promise | cost never above 3 x hindsight + spill, after every payment of every coin | met: 0 failures in 36,990 payments | met: 0 failures in 33,855 |
| 2. In practice | all coins together at most 2 x hindsight | met: 1.71 times | met: 1.52 times |
| 3. Worst case | the worst coin is closer to hindsight than the worst coin of `forecast`, `alwaysOn` and `sign` | met: 2.18, against 2.79, 8.28 and 29.41 | met: 1.67, against 2.13, 6.05 and 29.19 |
| 4. Not chance | cheaper than at least 950 of the 1,000 placebos | met: 993 | met: 998 |
| 5. Money | net return above zero, maximum drawdown at most 4 % | met: +89.85 %, 2.36 % | **not met**: +78.57 %, 7.78 % |
| 6. Against holding | return divided by maximum drawdown above `coinOnly` | met: 38.0 against 8.3 | met: 10.1 against 1.7 |
| 7. Extra, not needed | all coins together cheaper than each of the three controls | met | met |

The entry passes if set A meets marks 1 to 6. Below 20 switches, marks 2, 3, 4 and 7 count as undecided. Mark 7 is apart
because a rule built for the worst case may cost a little on average: the mark says whether it did.

## Results

Cost of deciding, in % of the position over the whole period. Lower is better.

| Coin | Best with hindsight | Bucket | Times best | Switches | `forecast` | `alwaysOn` | `sign` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| BTC | 5.25 | 8.03 | 1.53 | 9 | 8.59 | **6.82** | 154.31 |
| ETH | 5.76 | 9.17 | 1.59 | 11 | 9.87 | **7.66** | 162.97 |
| BNB | 7.58 | **16.55** | 2.18 | 27 | 21.15 | 62.72 | 22.58 |
| XRP | 10.63 | 16.76 | 1.58 | 17 | 19.18 | **16.70** | 218.06 |
| ADA | 12.66 | 20.98 | 1.66 | 26 | 23.16 | **18.69** | 202.95 |
| **Set A** | 41.87 | **71.49** | 1.71 | 90 | 81.94 | 112.59 | 760.87 |
| SOL | 12.06 | **19.57** | 1.62 | 21 | 25.74 | 72.91 | 206.82 |
| LTC | 5.75 | 8.09 | 1.41 | 7 | 10.07 | **6.66** | 167.85 |
| DOGE | 10.16 | 16.99 | 1.67 | 19 | 16.10 | **13.74** | 194.87 |
| LINK | 5.94 | 8.25 | 1.39 | 7 | 8.16 | **6.37** | 152.28 |
| DOT | 10.83 | **15.18** | 1.40 | 14 | 17.71 | 35.61 | 195.69 |
| **Set B** | 44.74 | **68.07** | 1.52 | 68 | 77.78 | 135.29 | 917.51 |

It behaves like an insurance. On seven of the ten coins, never switching was cheaper, by at most 3.3 points. On BNB, SOL
and DOT, never switching cost 20 to 53 points more. The rule wins in total because of those three.

The account, after fees:

| Run | Set A return | Drawdown | Set B return | Drawdown |
| --- | ---: | ---: | ---: | ---: |
| **Submitted rule** | **+89.85 %** | **2.36 %** | **+78.57 %** | **7.78 %** |
| `forecast` | +87.88 % | 2.69 % | +75.81 % | 6.70 % |
| `alwaysOn` | +80.04 % | 2.62 % | +93.50 % | 10.84 % |
| `coinOnly`, buy and hold | +637.33 % | 76.72 % | +140.82 % | 83.82 % |
| Submitted rule, 0.05 % dearer per fill | +85.32 % | 2.29 % | **-123.79 %** | **account lost** |
| *Added after seeing the results:* | | | | |
| With `maxSlot` 0.21 | +74.42 % | 1.67 % | +68.98 % | 2.46 % |
| With `maxSlot` 0.21, 0.05 % dearer | not run | | +66.01 % | 2.88 % |

On set B `alwaysOn` earned more money than the rule although its cost of deciding was higher: the cost counts every coin's
position as equal, and the account's positions are not.

Set A by year. Funding, fees and the change of the gap between the two prices are in % of the starting equity:

| Year | Funding | Fees | Gap | Return % | Drawdown % | Fills |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2020 | 13.20 | -0.61 | 0.35 | 12.94 | 1.08 | 69 |
| 2021 | 46.37 | -0.96 | 0.17 | 40.36 | 2.36 | 78 |
| 2022 | 1.90 | -0.62 | 0.02 | 0.82 | 1.48 | 56 |
| 2023 | 8.58 | -0.38 | 0.02 | 5.14 | 1.13 | 36 |
| 2024 | 15.46 | -0.46 | 0.09 | 8.98 | 0.15 | 30 |
| 2025 | 4.89 | -0.45 | 0.08 | 2.47 | 0.15 | 34 |
| 2026 | 2.67 | -0.50 | 0.01 | 1.16 | 0.25 | 36 |

Half of all the money was made in 2021. 2025 returned 2.5 % and 2026, up to November, 1.2 %. The run pays no
interest on idle cash.

## The night it lost everything

A pair is resized only when a new month begins. In between, a coin that rises tenfold takes both legs with it. In set A the
short side reached 156 % of equity. In set B it reached 304 %, on 29 January 2021, when DOGE rose from 0.013 to 0.083 in
14 hours. The hedge still held at each hour's close, but any difference between the two prices was then multiplied by a
position three times the account. That is where the 7.78 % drawdown comes from.

The run with 0.05 % dearer fills held a DOGE position a fifth larger that night (3.72 against 3.09 million coins). The Engine walks one candle after the
other, so for a moment the coin was at its low of the hour, 0.040, while the perpetual still stood at 0.0688. Equity went
below zero, the venue closed every position at those prices, and the account ended at **-23,793 USDT**. The order of the
candles made it worse than one market would have been. But the submitted run got through the same night because its position
was smaller, not by design.

`maxSlot` is the remedy: at each hourly close, a coin worth more than 21 % of equity, 1.5 times its slot, is cut back to
14 %. **It was added after these results were seen, on the same data, so its figures are not a test.** One value was tried.
It is off by default because the judged run did not have it. **Anyone who runs this with money should turn it on.** It does
not touch the switching rule, so marks 1 to 4 are the same with it.

## Checked apart from the Engine

`check` rebuilds the account from the fills, the funding file and the candles, without the Engine's accounting. In the
submitted run its equity is within 0.000001 USDT of the Engine's at all 59,184 candle times, all 339 fills lie inside
their candle, and all 36,990 payments are booked correctly. No payment met unequal legs or another state than the rule's.
In set B, 9 of 33,855 payments met another state, and 423 met legs that differed by less than 0.001 % of equity.
`Hindsight.cs` works out the best schedule without using the strategy's code, and a test compares it with every schedule
there is on short histories.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin, and the tests, which need no data
dotnet build examples/community/sireadell-three-times-hindsight/strategy -c Release -o ./data/three-times-hindsight/plugins/three-times-hindsight
dotnet test examples/community/sireadell-three-times-hindsight/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-three-times-hindsight/tool -c Release -- binance --set a --out ./data/three-times-hindsight/binance --catalog ./data/three-times-hindsight/catalog-a

# marks 1 to 4 and 7
dotnet run --project examples/community/sireadell-three-times-hindsight/tool -c Release -- promise --set a --catalog ./data/three-times-hindsight/catalog-a

# the submitted run, buy and hold, marks 5 and 6, and the replay
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/three-times-hindsight/plugins backtest --config examples/community/sireadell-three-times-hindsight/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/three-times-hindsight/plugins backtest --config examples/community/sireadell-three-times-hindsight/evidence/a-buy-and-hold.json --output ./reports
dotnet run --project examples/community/sireadell-three-times-hindsight/tool -c Release -- money --catalog ./data/three-times-hindsight/catalog-a --bucket reports/sireadell-three-times-hindsight/result.json --hold reports/sireadell-three-times-hindsight-a-buy-and-hold/result.json
dotnet run --project examples/community/sireadell-three-times-hindsight/tool -c Release -- check --catalog ./data/three-times-hindsight/catalog-a --result reports/sireadell-three-times-hindsight/result.json
```

Set B: `binance --set b --from 2020-10` into `catalog-b`, then `evidence/set-b.json` and the other `b-` files the same way.
The dearer runs read a catalog made with `--extra-fee 0.0005`, in `costly-a` and `costly-b`, and are checked with
`--fee 0.0025`. Controls are checked with `--rule forecast`, `alwaysOn` or `coinOnly`. All outputs are in
`evidence/results/`, with a fingerprint of every data series in `a-data.txt` and `b-data.txt`.

Without a network connection, `sample` writes made-up data for two coins. It shows that the package works and says nothing
about markets:

```sh
dotnet run --project examples/community/sireadell-three-times-hindsight/tool -c Release -- sample --catalog ./data/three-times-hindsight/offline
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/three-times-hindsight/plugins backtest --config examples/community/sireadell-three-times-hindsight/evidence/offline.json --output ./reports
```

## Limits

- The promise is about the cost of switching, for equal positions. It says nothing about the size of the account's losses,
  as the DOGE night shows.
- Funding is valued at the perpetual's last price. The exchange uses its mark price.
- Both legs share one margin account and the coins count as collateral in full. On an exchange that does not do this,
  the shorts could be closed in a fast rise.
- No spread is charged. An order gets at most a tenth of a candle's volume.
- The hedged pair itself is not new here: #2136, #5095 and #4152 hold it with other switching rules. What is new is a rule
  with a limit that can be proved and checked.
