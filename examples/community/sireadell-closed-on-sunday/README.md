# Closed on Sunday

**Result: from January 2024 to November 2026 it saved 5.9 cents on each 100 dollars, against buying half on Sunday and half on Monday. That is over 608 purchases on
152 separate weekends. All seven pass marks were met. In a second set of six other currencies it saved nothing (0.2 cents), and in 2026 almost nothing in the first set either (0.6).**

Somebody changes 100 dollars into euros, gold or dollars every week and will go on doing so. At the weekend the banks are shut, but
Binance still sells euros. **If the price is lower than on Friday, buy on Sunday evening. If not, wait for Monday morning.** The
amount never changes. Only the moment does.

**What it is not.** It is not a way to make money. It saves a little more than half of one trading fee of 10 cents. It cannot be traded on its
own, because buying and selling costs 20 cents. Had each purchase been 100 dollars, 60,800 dollars would have been spent, 61 paid in fees, and 36 saved. It is a small thing, measured carefully: a
purchase that happens anyway, moved by twelve hours.

**The plainest advice in these figures is not the rule.** Most of the gain comes from not buying at a dear Sunday. Somebody who always buys on Monday does nearly as well: the rule is ahead of that by
2.9 cents, less than a third of the fee, and with a `t` of 1.5 this may be luck.

`EURUSDT`, `PAXGUSDT`, `USDTTRY` and `USDTBRL` on Binance spot, candles of one hour, buying only, no loan.

## Why it might work

On Friday evening the market that sets the price of the euro, of gold, of the lira and of the real stops. What a Binance pair does until Sunday
evening comes from a few buyers and sellers, not from the market that knows. On Monday that market is back and may pull the price
part of the way home. That prices move less when exchanges are shut is old knowledge (French and Roll, 1986), and so is that prices
outside trading hours are noisier (Barclay and Hendershott, 2003). I know of no paper on weekends in currency pairs at a crypto exchange.

Coins have no home market that shuts. So on them the rule should do nothing, and on other weekdays neither. Both are tested.

## Why the fee does not matter here

1. With a fee `f`, `D` dollars buy `D / (1 + f) / price`, on Sunday and on Monday alike.
2. So coins under the rule divided by coins under any other schedule of the same money has the same `1 / (1 + f)` above and below, and it falls out.

The rule pays the same fee as anybody who buys anyway. With `S` and `M` the prices of Sunday and Monday, the gain over half the money on each day
is exactly `(M - S) / (M + S)` when it buys on Sunday, and the same with the other sign when it waits. An example: Sunday 1.20,
Monday 1.25. Bought on Sunday, 100 dollars give 83.33 euros. Half and half gives 81.67. The gain is 2.04 %. A test checks the two lines
for fees from 0 to 2,000 %, and the Engine gives the same gains with fees of 0, 0.1 and 5 %.

## Rules

| Part | Rule | Why |
| --- | --- | --- |
| Friday's price | the close at Friday 21:00 UTC | the currency week ends at 17:00 in New York, which is 21:00 or 22:00 UTC |
| Sunday's price | the close at Sunday 20:00 UTC | a full hour before the purchase, so that one odd last trade cannot make both the signal and the gain |
| Lower than Friday | market order at Sunday 21:00, filled at the open of the next candle | the last hour before the home market returns |
| Higher or equal | market order at Monday 09:00 | London is open. Twelve hours was the first value tried |
| Amount | 100 USDT, 100 BRL or 1,000 TRY in each market every week, about 20 dollars in each of the second set | nothing to tune |
| A thin hour | an order takes at most a tenth of a candle's volume. The rest is sent an hour later, and given up on the next Friday | |
| A price is missing | no trade in the hour before Friday 21:00 or Sunday 20:00: wait for Monday | |
| Maintenance, a market that ends | no order while nothing has traded for three hours | |
| Cost | 0.10 % of every fill | |

**No number was fitted.** There is no threshold, only lower or not lower.

**Risk limits.** One purchase a week in each market, never more than its amount, never a sale, no loan. The worst that the rule itself can do
is to buy twelve hours before or after somebody else. What is bought can still fall, and that is not the rule's business.

**Summer time.** All hours are UTC and stay the same all year. In the American summer Sunday 21:00 is the minute the currency market opens, in
winter it is an hour before. Hours that follow the clocks of New York would fit better, but that would be a second choice made after
seeing prices. The report shows summer and winter apart.

**Holidays.** The rule knows none. On Good Friday or Christmas it buys as in any week. The report shows those weeks apart.

## How it is judged

**2020 to 2023 was used to design the rule** (the lira from Christmas 2019). Every variant is in `evidence/trials.md`. It began as another idea, a better hour to
buy coins, which failed.

**The main weakness is how the markets were chosen.** I looked at 15 pairs of currencies and gold, and then kept the six with a large and free home
market: euro, pound, Australian dollar, gold, lira, real. That reason is fair, but I knew by then that the rouble and the peso of Argentina had
been bad. All 15 together gave +2.4 cents, the six +4.4.

So there are two tests. **2024 to November 2026 was run once, after the rules were pushed.** The rules, the code, the run files and the marks are in
[commit 296d491](https://github.com/Sireadell/bytex/tree/296d491fb2be0b6d215ee3fc365b574954b8b5af/examples/community/sireadell-closed-on-sunday), pushed before any price file of these markets
after 2023 was downloaded. Nothing in them was changed afterwards.

- **The four of the six that still trade**: EURUSDT, PAXGUSDT, USDTTRY, USDTBRL. Binance removed the pound and the Australian dollar in 2023. The marks
  below are on these four, all in one run and one account.
- **A second set with no mark**: USDTZAR, USDTMXN, USDTCOP, USDTPLN, USDTARS, USDTUAH. These are the other currencies against USDT with files for at
  least 30 of the 35 months. Their home markets are smaller, or money cannot move freely. They stand in the same table. Left out with fewer months: the
  currencies of the Czech Republic, Romania, Indonesia, Nigeria, the Emirates, Kazakhstan, Thailand and Russia. Left out as doubles: tokens of the euro and a second gold token.

**Known beforehand.** From the news I knew that gold rose strongly in these years, that the lira kept falling, and that PAXG jumped on a weekend in April 2024. That weekend turned out to be the best of
all 152. Without it the gain is 5.4 cents. Bitcoin's prices of these years had been used in other entries of mine. Here it is only in a control.

Gain means against half the money on Sunday and half on Monday, in cents for each 100 dollars. All fills are the Engine's. Purchases of one weekend share its news,
so each week counts once, as the mean over its markets, and `t` comes from the weeks. The rule and the fixed days run apart, since orders in one run share a
candle's volume.

| Mark | Passes when | 2020 to 2023 | **2024 to November 2026** |
| --- | --- | ---: | --- |
| 1 | mean gain at least 2.0 cents | 4.3 | met: 5.9 |
| 2 | `t` at least 1.65 | 3.8 | met: 4.4 |
| 3 | better than always Sunday and than always Monday | by 5.9 and 2.9 | met: by 9.1 and 2.9. Against Monday `t` is only 1.5 |
| 4 | above 0 in at least 3 of the 4 markets | 4 of 4 | met: 4 of 4 |
| 5 | better than the same rule on each of the six other weekdays | best of them 0.5 | met: best of them 2.0 |
| 6 | weekends that moved the price by 0.5 % or more gain more than the others | 10.5 against 1.5 | met: 9.1 against 6.2 |
| 7 | above 0 in at least 2 of the 3 years | 3 of 4, not 2020 | met: 3 of 3, but 2026 only by 0.6 |

The column of the design years is for the same four markets. Before the run I named mark 2 as the most likely to fail. I put its chance at 66 % if the effect was as large as before, and at 44 % if it was
40 % smaller. That came from drawing 152 weeks at random from a notebook that left out weeks with an unchanged price. The Engine buys in those weeks too, and the same draw from its weeks gave 95 % and 63 %. I trusted the lower pair more.

Not evidence, but the run would be wrong without them: one purchase in every week, never more than the amount, every fill the same in the replay, and no choice that
needs a candle which ended after its order was sent. All four hold.

Controls: six other weekdays, 12 large coins, the opposite choice, 1,000 coin tosses, both purchases one hour later, Sunday up to 10 cents dearer, 32 pairs of other hours,
each market left out once.

## Results

### The test, January 2024 to November 2026

All fills are the Engine's. Gains in cents for each 100 dollars against half and half, number of purchases in brackets. The last two columns compare with a fixed day.

| Market | 2024 | 2025 | 2026 | All | t | against always Sunday | against always Monday |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| EURUSDT | 7.7 (52) | 7.1 (52) | 3.3 (48) | 6.1 (152) | 4.7 | 4.7 | 7.5 |
| PAXGUSDT | 13.4 (52) | 12.7 (52) | **-17.0** (48) | 3.5 (152) | 0.8 | 4.8 | 2.8 |
| USDTTRY | 4.3 (52) | 4.0 (52) | 0.8 (48) | 3.1 (152) | 2.3 | 8.2 | **-1.9** |
| USDTBRL | 8.5 (52) | 9.4 (52) | 15.4 (48) | 11.0 (152) | 4.9 | 18.8 | 3.3 |
| **The four, each week once** | **8.5** | **8.3** | **0.6** | **5.9 (608)** | **4.4** | **9.1** | **2.9** |
| Their t | 4.3 | 3.7 | 0.2 | | | 5.2 | 1.5 |
| USDTZAR | -0.9 (52) | 8.5 (52) | 2.0 (48) | 3.2 (152) | 1.7 | 10.1 | -3.5 |
| USDTMXN | -4.2 (38) | -0.2 (52) | 2.7 (48) | -0.3 (138) | -0.1 | -3.3 | 2.9 |
| USDTCOP | -0.3 (30) | -2.7 (52) | 3.0 (48) | 0.0 (130) | 0.0 | -2.9 | 2.9 |
| USDTPLN | 4.0 (52) | 8.3 (52) | 1.4 (26) | 5.2 (130) | 1.7 | 11.1 | -0.4 |
| USDTARS | -0.2 (52) | -9.0 (52) | 0.3 (48) | -3.1 (152) | -0.9 | 0.6 | -6.3 |
| USDTUAH | -6.5 (52) | -3.1 (52) | -1.7 (38) | -3.9 (142) | -2.3 | 0.1 | -7.8 |
| **Second set, no mark** | **-1.0** | **0.3** | **1.5** | **0.2 (844)** | **0.2** | **2.8** | **-2.1** |
| All ten together | 3.0 | 3.5 | 1.3 | 2.6 (1,452) | 2.4 | 5.4 | 0.0 |

What was paid on average for one coin:

| Market | The rule | Always Sunday | Always Monday | Bought on Sunday |
| --- | ---: | ---: | ---: | ---: |
| EURUSDT | 1.11819 | 1.11872 | 1.11903 | 74 of 152 |
| PAXGUSDT | 3,148.05 | 3,150.30 | 3,149.65 | 59 of 152 |
| USDTTRY | 38.7601 | 38.7933 | 38.7523 | 61 of 152 |
| USDTBRL | 5.41186 | 5.42191 | 5.41368 | 13 of 152 |

How to read it:

- **The second set says that this is not a law of closed markets.** Over all ten pairs the rule is no better than always buying on Monday. Either a large and free home market
  matters, which was the reason given beforehand, or the choice of the first markets flatters them. These data cannot tell.
- **The real is another story than the euro.** USDT was no cheaper in Brazil on Sunday evening than on Friday on 139 of 152 weekends, so the rule bought there on only 13 Sundays. Most of its 11.0 cents is that.
- **Gold lost in 2026**, on 30 of 48 weekends. Its moves went on instead of turning back. The four worst purchases cost 250, 167, 145 and 119 cents each. The other three markets together made 6.5 cents in that year.
- One purchase varies by 32 cents. One in twenty ended more than 33 cents behind half and half, one in twenty more than 48 ahead. 64 % ended ahead.

### Controls, same period

| | Gain | t |
| --- | ---: | ---: |
| **The rule** | **5.9** | **4.4** |
| The same rule 1 to 6 days later | 0.4, -0.4, 0.3, -0.6, -0.6, 2.0 | at most 1.3 |
| The same rule on 12 large coins | -10.0 | -1.1 |
| The opposite choice | -5.9 | -4.4 |
| A coin toss for each purchase, 1,000 times | 90 % between -2.2 and 2.2, none as high as the rule | |
| Both purchases one hour later | 6.0 | 4.4 |
| Without the euro, gold, the lira, the real | 5.9, 6.7, 6.9, 4.2 | 3.4, 6.3, 4.2, 2.6 |
| The largest and smallest 1 % of gains cut | 6.3 | 6.2 |
| 32 pairs of other hours | all above 0, 1.0 to 10.9 | |
| American summer, winter | 5.7, 6.4 | 3.2, 3.3 |
| Good Friday, Easter, Christmas and New Year | 20.0, but only 4 weekends | 1.5 |

**A dearer Sunday eats the lead over Monday.** Candles do not show the gap between bid and ask. If it made each Sunday purchase 5 cents dearer, the rule would be 1.2 cents ahead of always Monday, and with 10
cents 0.5 behind.

### The design years

1,084 purchases in 209 weeks, all six markets, from the Engine.

| Market | 2020 | 2021 | 2022 | 2023 | All | t |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| EURUSDT | -3.2 (52) | 8.3 (53) | 6.0 (52) | 4.6 (51) | 3.9 (208) | 2.9 |
| GBPUSDT | 10.8 (23) | 10.0 (53) | -0.7 (52) | 5.3 (51) | 5.7 (179) | 3.3 |
| AUDUSDT | -2.1 (21) | 6.4 (53) | 9.1 (52) | 12.9 (21) | 7.0 (147) | 3.4 |
| PAXGUSDT | 5.9 (18) | 2.9 (53) | 7.3 (52) | 2.5 (51) | 4.4 (174) | 1.9 |
| USDTTRY | 0.7 (52) | 19.1 (53) | 2.3 (52) | 2.7 (51) | 6.3 (209) | 2.2 |
| USDTBRL | 4.8 (11) | 5.7 (53) | 6.4 (52) | 4.8 (51) | 5.6 (167) | 3.5 |
| **All, each week once** | **-0.9** | **8.7** | **5.1** | **4.7** | **4.4** | **4.7** |

On the other six weekdays it gave between -1.2 and +0.6, on 12 coins -4.8 (t -0.5).

## Checked apart from the Engine

`check` works the run out again from the candles alone, without the strategy's code. All 608 fills are the same in hour, price and coins. Its price table refuses any candle that had not ended
when an order was sent, and a test shows that it finds a choice that peeks one hour ahead. The same holds for the other runs in `evidence/results/`.

## Reproduce

Engine 1.0.3, `main` at `3019939`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin, and the tests, which need no data
dotnet build examples/community/sireadell-closed-on-sunday/strategy -c Release -o ./data/closed-on-sunday/plugins/closed-on-sunday
dotnet test examples/community/sireadell-closed-on-sunday/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- binance --out ./data/closed-on-sunday/binance --catalog ./data/closed-on-sunday/catalog

# the submitted run, both fixed days, the six other weekdays and the second set
for run in backtest evidence/fixed evidence/weekdays evidence/second evidence/second-fixed; do dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/closed-on-sunday/plugins backtest --config examples/community/sireadell-closed-on-sunday/$run.json --output ./reports; done

# result.json counts the value of what is held, in three currencies. That is the market's doing and not the rule's: what matters is the price paid, below
# expected: 608 orders, totalPnl 1835.17314993 USDT, 46713.28 TRY, 486.15 BRL, maxDrawdownPercent 20.23 in USDT

# what each purchase cost, worked out again without the strategy; then the marks with the table of all ten markets; then the controls
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- check --config examples/community/sireadell-closed-on-sunday/backtest.json --catalog ./data/closed-on-sunday/catalog
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- marks --rule examples/community/sireadell-closed-on-sunday/backtest.json --fixed examples/community/sireadell-closed-on-sunday/evidence/fixed.json --weekdays examples/community/sireadell-closed-on-sunday/evidence/weekdays.json --second examples/community/sireadell-closed-on-sunday/evidence/second.json --second-fixed examples/community/sireadell-closed-on-sunday/evidence/second-fixed.json --catalog ./data/closed-on-sunday/catalog
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- controls --rule examples/community/sireadell-closed-on-sunday/backtest.json --catalog ./data/closed-on-sunday/catalog
```

If `data.binance.vision` cannot be reached, add `--base https://s3-ap-northeast-1.amazonaws.com/data.binance.vision` to `binance`, Binance's own storage behind it.

The importer reads January 2024 to November 2026 of the ten markets and nothing else, whatever the archive holds by then. The other runs in `evidence/` read these catalogs, made by the same command:

| Runs | Catalog | Options that differ |
| --- | --- | --- |
| `late` | `catalog` | none |
| `coins` | `catalog-coins` | `--set coins` |
| `dev`, `dev-fixed`, `dev-weekdays`, `dev-late` | `catalog-dev` | `--set development --from 2019-12 --to 2023-12` |
| `dev-coins` | `catalog-dev-coins` | `--set coins --from 2019-12 --to 2023-12` |

Without a network connection, `sample` writes made-up prices that go back a third of the way each Monday because they are written that way. It shows that the package works and says nothing
about markets:

```sh
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- sample --catalog ./data/closed-on-sunday/offline
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/closed-on-sunday/plugins backtest --config examples/community/sireadell-closed-on-sunday/evidence/offline.json --output ./reports
dotnet run --project examples/community/sireadell-closed-on-sunday/tool -c Release -- check --config examples/community/sireadell-closed-on-sunday/evidence/offline.json --catalog ./data/closed-on-sunday/offline
```

## Limits

- The money is small. 6 cents a week on 100 dollars is about 3 dollars a year.
- 152 weekends are not many, and the markets share the dollar.
- Candles show trades, not the gap between bid and ask. That gap is paid on both days, and it may be wider on Sunday.
- Brazil's own market opens at 12:00 UTC, after the Monday purchase. By 09:00 only the trading of the real abroad is back.
- Real news can come at a weekend. Then the move goes on and the rule buys too early. The rouble is an example: over its years, with 2022 in them, the rule lost 3.9 cents a week.
- Gold and currencies can now be traded round the clock in more places than in 2020. That may have ended the effect.
- Price and lot steps are the finest that each market's own files show, since the archive keeps no list of past ones.

## Files

| File | What it is |
| --- | --- |
| `strategy/WeekendRule.cs` | the whole rule, without an exchange |
| `strategy/ClosedOnSundayStrategy.cs` | candles in, orders out, save and restart |
| `tool/` | importer, replay, table of purchases, marks, controls, made-up data |
| `tests/` | 63 tests: the example by hand, the two lines about the fee, both clock changes, holidays, missing prices, maintenance, thin and ended markets, restarts, and choices that peek |
| `backtest.json`, `result.json` | the submitted run. The result is without indentation, to keep it small |
| `evidence/purchases.csv` | its 608 purchases: both prices that decided, what was paid, what each fixed day cost |
| `evidence/*.json` | the run files of all other versions |
| `evidence/trials.md` | every variant tried while designing the rule |
| `evidence/results/` | the output of every run, a fingerprint of every data series, and the SHA-256 of all 336 files (`files.txt`) |
| `CHANGES.md` | what changed after the freeze |
