# Closed on Sunday

**Status: frozen, not run. No price of 2024 or later has been read for these markets.**

Somebody changes 100 dollars into euros, gold or dollars every week and will go on doing so. At the weekend the banks are shut, but
Binance still sells euros. **If the price is lower than on Friday, buy on Sunday evening. If not, wait for Monday morning.** The
amount never changes. Only the moment does.

**What it is not.** It is not a way to make money. In the years it was designed on, it saved about 4 cents on 100 dollars. That is less than
half of one trading fee of 10 cents. It cannot be traded on its own, because buying and selling costs 20 cents. It is a small
thing, measured carefully: a purchase that happens anyway, moved by twelve hours.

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

So there are two tests on 2024 to November 2026, run once:

- **The four of the six that still trade**: EURUSDT, PAXGUSDT, USDTTRY, USDTBRL. Binance removed the pound and the Australian dollar in 2023. The marks
  below are on these four, all in one run and one account.
- **A second set with no mark**: USDTZAR, USDTMXN, USDTCOP, USDTPLN, USDTARS, USDTUAH. These are the other currencies against USDT with files for at
  least 30 of the 35 months. Their home markets are smaller, or money cannot move freely. They stand in the same table. Left out with fewer months: the
  currencies of the Czech Republic, Romania, Indonesia, Nigeria, the Emirates, Kazakhstan, Thailand and Russia. Left out as doubles: tokens of the euro and a second gold token.

**Known beforehand.** No price file of these ten pairs after 2023 has been opened for this work. From the news I know that gold rose strongly in these years, that the lira kept falling,
and that PAXG jumped on a weekend in April 2024. In a rising market waiting for Monday costs money.

Gain means against half the money on Sunday and half on Monday, in cents for each 100 dollars. All fills are the Engine's. Purchases of one weekend share its news,
so each week counts once, as the mean over its markets, and `t` comes from the weeks. The rule and the fixed days run apart, since orders in one run share a
candle's volume.

| Mark | Passes when | 2020 to 2023, the four | the six |
| --- | --- | ---: | ---: |
| 1 | mean gain at least 2.0 cents | 4.3 | 4.4 |
| 2 | `t` at least 1.65 | 3.8 | 4.7 |
| 3 | better than always Sunday and than always Monday | by 5.9 and 2.9 | by 3.8 and 5.3 |
| 4 | above 0 in at least 3 of the 4 markets | 4 of 4 | 6 of 6 |
| 5 | better than the same rule on each of the six other weekdays | best of them 0.5 | 0.6 |
| 6 | weekends that moved the price by 0.5 % or more gain more than the others | 10.5 against 1.5 | 11.9 against 2.1 |
| 7 | above 0 in at least 2 of the 3 years | 3 of 4, and not in 2020 | 3 of 4 |

**Mark 2 is the most likely to fail.** Before the run I put its chance at 66 % if the effect is as large as before, and at 44 % if it is 40 % smaller. That came from drawing
152 weeks at random from a notebook that left out weeks with an unchanged price. The Engine buys in those weeks too, and the same draw from its weeks gives 95 % and 63 %. I
trust the lower pair more.

Not evidence, but the run is wrong if they fail: one purchase in every week, never more than the amount, every fill the same in the replay, and no choice that
needs a candle which ended after its order was sent.

Controls: six other weekdays, 12 large coins, the opposite choice, 1,000 coin tosses, both purchases one hour later, Sunday up to 10 cents dearer, 32 pairs of other hours,
each market left out once.

## Results of the design years

From the Engine, 1,084 purchases in 209 weeks. Gains in cents for each 100 dollars, number of purchases in brackets.

| Market | 2020 | 2021 | 2022 | 2023 | All | t |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| EURUSDT | -3.2 (52) | 8.3 (53) | 6.0 (52) | 4.6 (51) | 3.9 (208) | 2.9 |
| GBPUSDT | 10.8 (23) | 10.0 (53) | -0.7 (52) | 5.3 (51) | 5.7 (179) | 3.3 |
| AUDUSDT | -2.1 (21) | 6.4 (53) | 9.1 (52) | 12.9 (21) | 7.0 (147) | 3.4 |
| PAXGUSDT | 5.9 (18) | 2.9 (53) | 7.3 (52) | 2.5 (51) | 4.4 (174) | 1.9 |
| USDTTRY | 0.7 (52) | 19.1 (53) | 2.3 (52) | 2.7 (51) | 6.3 (209) | 2.2 |
| USDTBRL | 4.8 (11) | 5.7 (53) | 6.4 (52) | 4.8 (51) | 5.6 (167) | 3.5 |
| **All, each week once** | **-0.9** | **8.7** | **5.1** | **4.7** | **4.4** | **4.7** |

- On the other six weekdays: +0.6, 0.0, -1.2, -0.5, -0.6, +0.4. On 12 coins: -4.8 (t -0.5).
- One purchase varies by 28 cents. One in twenty ends more than 33 cents behind, one in twenty more than 48 ahead.
- **A dearer Sunday eats it.** If buying on Sunday cost 10 cents more than on Monday, through a wider gap between bid and ask, the rule on the four markets would be 1.0 cent behind
  always Monday. Candles do not show that gap.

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

- The money is small. 4 cents a week on 100 dollars is about 2 dollars a year.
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
| `backtest.json` | the submitted run |
| `evidence/*.json` | the run files of all other versions |
| `evidence/trials.md` | every variant tried while designing the rule |
| `evidence/results/` | the output of every run |
| `CHANGES.md` | what changed after the freeze |
