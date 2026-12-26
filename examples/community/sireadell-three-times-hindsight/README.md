# Three times hindsight

RESULT_LINE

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
| Legs | none | never left unequal: if one fills less, the larger is cut to it at the next close |
| Brake | `brake`, `brakeDays` | equity 5 % under its best daily close closes every pair for 30 days |
| Leverage | venue | spot is paid in full; the perpetual uses a quarter of its value as margin |

What can still go wrong: the perpetual can trade away from the coin for days, which shows as a loss until it closes; an
exchange can fail with both legs on it; and shorts can be closed by the exchange when a coin rises fast if its coins are
not accepted as collateral. The run keeps both legs in one margin account.

## How it is judged

Rules, code and marks were committed locally before any price or funding file was read for this strategy, and not changed
after. They were not published before the run. One version of the rule was run. Two other bucket sizes are printed for
information and choose nothing.

What was known beforehand: that funding on large coins is positive more often than not, and that other entries here hold
the same hedged pair with other switching rules. The coins are ones that are still large today.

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
| 1. The promise | cost never above 3 x hindsight + spill, after every payment of every coin | TBD | TBD |
| 2. In practice | all coins together at most 2 x hindsight | TBD | TBD |
| 3. Worst case | the worst coin is closer to hindsight than the worst coin of `forecast`, `alwaysOn` and `sign` | TBD | TBD |
| 4. Not chance | cheaper than at least 950 of the 1,000 placebos | TBD | TBD |
| 5. Money | net return above zero, maximum drawdown at most 4 % | TBD | TBD |
| 6. Against holding | return divided by maximum drawdown above `coinOnly` | TBD | TBD |
| 7. Extra, not needed | all coins together cheaper than each of the three controls | TBD | TBD |

The entry passes if set A meets marks 1 to 6. Below 20 switches, marks 2, 3, 4 and 7 count as undecided. Mark 7 is apart
because a rule built for the worst case may cost a little on average: the mark says whether it did.
