# Umbrella

For somebody who owns Bitcoin and Ether and wants to go on owning them. Once a month half of every coin is sold short with a perpetual, and the other half is insured with a put. That monthly change, on the 1st, is called a roll here.

A perpetual is a futures contract that never ends. Its holders pay each other every eight hours to keep its price near the coin's: mostly, those who are long pay those who are short. That payment is called funding. A put is the right to sell a coin at a fixed price, the strike, until a fixed day. It costs a premium.

The two fit together. The short protects from the first dollar and is mostly paid for it, but it gives away the rise and goes on losing in a deep fall. The put costs money every month, but it ends the loss at a price written in a contract, and it leaves the rise alone.

**What to expect.** Over 46 months 1 became 1.45, against 1.75 for the same coins without a hedge. The worst month lost 6.8% instead of 24.9%. That is what it costs and what it buys.

**A plain bigger short did as well for less in this period.** Shorting 0.723 of every coin and buying no puts has the same worst month, a smaller drawdown (the fall from the highest value so far), and ended at 1.56. The put earns its price in two cases: when the two coins together end a month more than about 25% down, or when they rise strongly, because a smaller short keeps more of the rise. Such a fall never came: from roll to roll the worst was 24.9%, though within a month they were down by as much as 29% at an 8-hour close. Strong rises did come. In 13 of the 46 months, all of them rising, the Umbrella did better than that short. It was not enough to make up for the rest.

| | |
|---|---|
| Markets | on OKX: BTC and ETH, their USDT perpetuals, and puts on both |
| Input | the 8-hour close of coin and perpetual, every funding payment, option prices worked out from OKX's option trades |
| Trades | market orders, once a month: on the 1st at 00:01 UTC, at the prices of 00:00. Nothing in between |
| Language | C# |
| Runs | as a backtest |

## Rules

**On the 1st of every month,** in this order:

1. Sell last month's puts at the bid.
2. Value the account, with coins at the bid and shorts at the ask. Half of it is for BTC and half for ETH.
3. Buy puts for half the coins, at the ask. The strike is the one nearest to 90% of the coin's price among those that traded in the 48 hours before; of two that are equally near, the lower. They end on the last Friday of the next month, about eight weeks away, so they are sold with about four weeks left.
4. Put the rest of the coin's half into the coin itself. All fees are planned for, so nothing is borrowed on this day.
5. Short half a coin of the perpetual for every coin owned.

Nothing is predicted and nothing is chosen.

**Risk.**

| Rule | What it does |
|---|---|
| Put first | the put is bought before the coins are topped up |
| No usable put | a put needs a price of that moment and enough on offer for the whole order. Without one the perpetual covers its part too, until the next month |
| Short | never more than the coins that are really held |
| Margin | before a short is raised, its margin must be free in the account. A loss that is still open counts against it, a gain does not count for it. The short is raised only as far as the margin goes |
| Old prices | the run stops if a coin, a perpetual or a put that is held has no price of that moment, or if last month's put cannot be sold |

In the backtest a put was there every time, the margin was always free and the run never stopped.

**One account.** Coins, perpetuals and options are held in one account in USDT, as a holder can do on OKX. The coins are the collateral, with a haircut of 10%: a tenth of what a coin cost is set aside, so on the day it is bought it counts for 90% of its price. Puts count for nothing. The run starts with 100,000 USDT and buys the coins on the first day.

**Settings,** at the top of `Umbrella.cs`. `backtest.json` repeats the defaults.

| Setting | Default | |
|---|---|---|
| `coins` | BTC, ETH | each gets the same share of the account |
| `shortShare` | 0.5 | coins shorted for each coin owned |
| `insuredShare` | 0.5 | coins insured for each coin owned. The two together are at most 1 |
| `strike` | 0.90 | the strike wanted, as a share of the price |

**Costs and fills assumed.**

| | |
|---|---|
| Fee, maker and taker alike | coins 0.10%, perpetuals 0.05% |
| Option fee | 0.03% of the coin's price for each coin insured, at most 12.5% of the option's price, on buying and on selling |
| Price of coins and perpetuals | the 8-hour close, 0.02% worse on either side |
| Price of puts | an option's price is quoted as a volatility, how much the coin is expected to swing in a year, in percent. Buying is 1.5 points above a fitted line, selling 1.5 below; see [Option prices](#option-prices) |
| Size on offer | an order fills whole |
| Order sizes | coins and shorts in steps of 0.0001 BTC and 0.001 ETH, rounded down; puts in OKX's contracts of 0.01 BTC and 0.1 ETH, rounded to the nearest |
| Margin | the account trades at 10 times leverage at most: a short ties up a tenth of its value. The account would be liquidated below 10% of its coins, all of its puts and 1% of its shorts, added up |
| Funding | every payment OKX published, on the short's value at that moment. Cash that is not in use earns nothing |

Nothing is random.

## Result

From 2023-02-01 to 2026-12-01, starting with 100,000 USDT. All five are the same strategy with other settings.

| | **Umbrella** | No hedge | Half short, no put | Put on everything | Short of 0.723, no put |
|---|---|---|---|---|---|
| 1 became | **1.452** | 1.749 | 1.706 | 1.408 | 1.555 |
| **A year** | **+10.2%** | +15.7% | +15.0% | +9.3% | +12.2% |
| **Worst month** | **-6.8%** | -24.9% | -12.4% | -13.4% | -6.8% |
| Largest drawdown | 31.0% | 60.1% | 35.1% | 53.5% | 20.5% |
| Best month | +21.4% | +44.9% | +23.3% | +40.5% | +13.7% |
| 2023, from February | +18.5% | +62.8% | +32.9% | +30.1% | +20.4% |
| 2024 | +36.1% | +81.6% | +50.0% | +52.6% | +34.1% |
| 2025 | +1.2% | -4.8% | +3.0% | -4.9% | +4.5% |
| 2026, to November | -11.1% | -37.8% | -16.9% | -25.4% | -7.8% |

Months go from the 1st to the 1st, years are cut on 1 January, both at 00:00 UTC. The drawdown is taken from one value a day, at 00:00 UTC.

**What it costs.** 5.5 points a year against no hedge. The 100,000 USDT became 145,167: +99,289 from the coins, -49,752 from the shorts, +18,021 funding, -19,828 from the puts and -2,562 fees. So the funding that the short received paid for nine tenths of the puts, before their fees. The premium is 2.0% of the account a month, and most of it comes back when the put is sold. `verify.py` rebuilds that sum from every fill and it closes to the cent.

**What the put is for.** A jump right after a roll, on average over the 46 rolls. The put counts only for what it pays at once.

| All prices move by | **Umbrella** | No hedge | Half short, no put | Put on everything | Short of 0.723, no put |
|---|---|---|---|---|---|
| -20% | **-7.0%** | -20.0% | -10.0% | -13.6% | -5.5% |
| -40% | **-7.0%** | -39.9% | -20.0% | -13.6% | -11.1% |
| -60% | **-7.0%** | -59.9% | -29.9% | -13.6% | -16.6% |
| +30% | **+12.7%** | +29.9% | +15.0% | +25.0% | +8.3% |

The loss ends at about 7%, 7.9% on the most expensive roll day, however deep the fall. The short of 0.723 has no such end, and it gives away more of a rise.

**The limit holds for one month, not for a slide.** Every month the strike follows the price down, and a gain made since the last roll is not insured. The hedged account was highest on 14 August 2025, the coins on 7 October. By July 2026 the coins had lost 60%. The hedged account lost between 0.8% and 6.6% in eight of the ten full months from September to June, 28% in all, and with the second half of August that made the drawdown of 31%.

> The engine's `summary.txt` differs in five places. It ends at 143,954, which leaves out the open positions' gain of 1,212. Its fees of 754 leave out the 1,808 for options, which are booked as module charges. Its drawdown of 31.03% looks at every price, not once a day. Its Sharpe of 0.51 counts 252 days a year. Its win rate of 22% and profit factor of 0.56 look at closed positions, and those are the puts alone: 70 of 90 lost money, as insurance does.

### How it was designed, and what that says about the result

- **This is the second design.** The first chose each month between buying a put and imitating one with a perpetual that follows the price. It failed the test that had been written for it beforehand.
- **The period had been seen.** This design was thought of after the results of the first one, on the same years. Its rules and conditions were written down before it was run, and no setting was changed after.
- **2022 is not in the test,** the year such a hedge is made for. OKX's option trades start in January 2023.
- The three conditions written beforehand:

| Condition | Here |
|---|---|
| No month loses more than 10% | met: 6.8% |
| The largest drawdown is at most 60% of the one without a hedge | met: 31.0 of 60.1, or 52% |
| It ends above the constant short that has the same worst month | **not met:** 1.452 against 1.555 |

They were first tested in a separate program on Binance's prices, with the same verdict: 1.485 against 1.595. There the first condition also had to hold at 15 other days and hours of the roll and in a model of 2022, and the second at 13 of the 15. Both held every time. The third held at 2 of the 15. At the five other hours the option prices came from real trades. At the ten other days they were the nearest roll day's line moved with DVOL, and both cases where the third condition held are among those. That program is not part of this folder.

So the put did not earn its place in these 46 months. What it buys is a limit fixed by contract instead of by hope, and its price is the 2.0 points a year between the first and the last column. For somebody who expects neither a fall of more than 25% in a month nor a strong rise, the bigger short does the same for less.

That short was found by trying shares in steps of 0.01 and then 0.001. Its worst month is -6.78%, with -6.81% and -6.76% for the shares beside it, against -6.77% for the Umbrella. A short that matches the largest drawdown instead is smaller, 0.566 of every coin. It ended at 1.669, with a worst month of -10.7%.

## Run it

Engine commit `0cc833d` (1.0.1), .NET SDK 10.0.405. Run from the repository root. No key is needed. On Windows write `python` for `python3`.

```sh
dotnet build examples/community/enragedpanda69-umbrella/Umbrella.csproj -c Release -o ./plugins/umbrella
dotnet run --file examples/community/enragedpanda69-umbrella/Fetch.cs -- data/umbrella
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./plugins backtest --config examples/community/enragedpanda69-umbrella/backtest.json --output ./reports
python3 examples/community/enragedpanda69-umbrella/verify.py reports/umbrella/result.json
```

| Step | Takes | Ends with |
|---|---|---|
| Fetch | about 8 minutes and 240 MB, one question at a time | `Total: 487 puts, 61757 quotes, 8392 funding rates` and `sha256 011a81831563e0c058e10e63d1452830ccf15d4989c21596cef88fde2edd3dc2` |
| Backtest | a few seconds | |
| Verify | a second | `sha256 0c16ad8f2d52310af9f53862c120a98094746e3ceb67814c9d9486625c85849e` |

The first checksum covers every price, payment, fee rate and margin in the catalog, the second the whole result except its three wall-clock fields. Both were made on macOS with an Apple processor. If the fetch is cut off, run it again; the answers are kept in `data/umbrella.answers`, which can be deleted afterwards.

The committed `result.json` is the engine's own file, whole. `verify.py` works on it without a run and prints the same:

```sh
python3 examples/community/enragedpanda69-umbrella/verify.py examples/community/enragedpanda69-umbrella/result.json
```

The other columns and the other shares named above come from one more file:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./plugins backtest --config examples/community/enragedpanda69-umbrella/versions.json --output ./reports
python3 examples/community/enragedpanda69-umbrella/verify.py reports/umbrella-versions-000/result.json
```

| Report | Version | `shortShare` | `insuredShare` |
|---|---|---|---|
| `reports/umbrella-versions-000` | No hedge | 0 | 0 |
| `reports/umbrella-versions-001` | Half short, no put | 0.5 | 0 |
| `reports/umbrella-versions-002` | Put on everything | 0 | 1 |
| `reports/umbrella-versions-003` | Short of 0.722, no put | 0.722 | 0 |
| `reports/umbrella-versions-004` | Short of 0.723, no put | 0.723 | 0 |
| `reports/umbrella-versions-005` | Short of 0.724, no put | 0.724 | 0 |
| `reports/umbrella-versions-006` | Short of 0.566, no put | 0.566 | 0 |

| File | What it does |
|---|---|
| `Umbrella.cs` | the strategy, the markets with their fees and margins, and the module that takes option fees |
| `OptionMath.cs` | the price of a put, its volatility, and the fitted line |
| `Fetch.cs` | builds the catalog |
| `verify.py` | works out the figures above from a result, without the engine's summary. To compare two versions month by month, put their lines "by month" side by side |

### Data

Everything comes from OKX's public history, apart from DVOL, which is Deribit's index of the volatility that its option prices expect.

- **Prices** are one-minute candles, from monthly files that are cut at 16:00 UTC. The price at 00:00 is the close of the minute before it. The last eight hours come from the daily file of 1 December 2026.
- **Funding** is every payment from OKX's monthly files. The last two, on 30 November at 16:00 and 1 December at 00:00, are in the December file. That was not out yet, so they are missing. They are worth about 2 USDT.
- **Option trades** are daily files, three for each roll day. Only the 48 hours before the roll are used.

### Option prices

The quotes are worked out from trades, by a rule that was fixed beforehand. OKX publishes past order books of options too, 60 to 580 MB for each coin and day; they are not used here.

1. Take every put trade of the 48 hours before the roll with 20 to 100 days left and a strike of 65% to 105% of the coin's price at that minute. Work out its volatility with Black and Scholes, without interest.
2. Fit a straight line through them: volatility against ln(strike / price) / square root of the years left. A trade counts by its size, at most 10 contracts. Every roll day had at least 62 trades; with fewer than 15 the fetch stops.
3. The ask is that line plus 1.5 points, the bid is the line minus 1.5 points.
4. The puts on offer are the strikes from 80% to 100% of the price at which that expiry traded in those 48 hours, as a put or a call.
5. Between two rolls there are only **marks**: the same line moved up and down with DVOL. They have no size, so nothing can trade on them. They shape the drawdown and never the end value.

These prices are worked out in floating point and rounded to a cent. From there on all money is counted in decimals.

### Option fees

The engine charges a share of the amount traded, at one rate for the life of an instrument. An option's fee is a share of the coin's price with a cap, so the rate differs with every trade. The strategy therefore works out each fee from the fill and hands it to a small simulation module, `optionFees`, which takes it from the account with the next event. The run stops if the module is missing.

## Tests

```sh
dotnet test examples/community/enragedpanda69-umbrella/tests
```

33 tests, a few seconds, no network. They run the strategy in the real engine on a made-up market where the answer can be worked out by hand. A fall of 40% and one of 90% cost the same. The short is half the coins. The premium is paid once and the put is sold at the bid. A short takes positive funding and pays negative. A missing put falls back to the short. One test changes everything after a moment and checks that nothing before it moves. The strategy's trading and risk rules were also broken on purpose, to see a test fail. `Fetch.cs` has no tests; its checksum stands for it.

## Limits

- **Option prices are a model on real trades, not quotes somebody could have hit.** The spread of 3 points is an assumption that was fixed beforehand. A first look at 20 of the trades in OKX's past order books suggests it is too wide: real asks were about 6% lower and real bids about 3% higher. That look is not part of this folder, and nothing was changed after it.
- In 16 of 92 cases less than 25,000 USDT of the put nearest to 90% had changed hands in the 48 hours before. That is what the strategy buys at the start, and it buys more later. Whether all of it would have filled at one price is not tested, and a larger account would have to ask that more often.
- OKX's options are priced, paid and settled in the coin. Here they are turned into USDT at the coin's price of that moment.
- The engine neither settles nor ends an option. The strategy always sells it weeks before its last day.
- **USDT is owed between rolls when prices rise,** because the short's loss is in USDT and the gain is in the coins. The most was 27,287 USDT, 19% of the account, on 29 February 2024. OKX asks no interest on the first 20,000 at the time of writing. The backtest charges none at all.
- The haircut of 10% is meant to be careful. OKX itself takes 2% off the first 20 Bitcoin at the time of writing.
- Everything is on one exchange. If that fails, neither the short nor the put helps.
- The limit of about 7% leaves out funding, which can turn against the short, and a perpetual that moves away from its coin.
- The first day buys all the coins, which costs 0.12%. A holder who already has them saves that. The last positions are valued, not closed.
- It has run on past data only, never live.
