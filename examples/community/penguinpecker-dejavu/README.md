# Dejavu

Two market-neutral books on four exchanges, the smaller one sized by the options market, and tested on coins that no longer exist. A book is a set of positions; market-neutral means that it should earn the same whether prices rise or fall.

The name comes from the test at the end: the strategy is replayed with its main signal handed to the wrong coins, to see whether luck would have done as well.

A perpetual is a futures contract that never ends. Its holders pay each other every few hours to keep its price near the coin's: mostly, those who are long pay those who are short. That payment is called funding.

**The router** buys a coin and shorts the same amount of its perpetual on whichever exchange pays shorts the most funding: Binance, Bybit, KuCoin or Hyperliquid. **The crowd book** shorts the coins that most accounts are long, and buys the ones they are not.

**What to expect.** About 5% a year with small losses, and most of it from the router. Since the start of 2025 it made only 1.4% a year, which is less than cash. The crowd book is a weak addition, not a proven edge.

| | |
|---|---|
| Markets | 8 large coins on spot and four perpetual exchanges; for the crowd book, 30 Binance perpetuals chosen anew each month, 178 coins in all, 25 of which have stopped trading |
| Input | 8-hour prices and every funding payment on each exchange, the long/short account ratio, and Deribit's DVOL index, the swings in Bitcoin that option prices expect |
| Trades | market orders, once a day: shorts and the crowd book at 00:01 UTC, coins at 00:02. The risk rules look again at 08:01 and 16:01 |
| Language | C# |
| Runs | as a backtest, and live on all four exchanges with paper money |

## Rules

**Router, 80% of equity.** For each of BTC, ETH, SOL, XRP, DOGE, BNB, AVAX and LINK, add up seven days of funding on each exchange and express it per year. An exchange counts once six days of payments are known.

1. Open on the best-paying exchange when it pays more than 10%. Close when none pays 3%. Move when another pays 5 points more.
2. A pair is 6% of equity in coins and the same amount short. Eight pairs would use 48% in coins and 32% in margin, which is the 80%.
3. If the exchange does not hold the margin yet, the money is sent first and the pair opens the next day.
4. The short goes first. A minute later, coins are bought to match the shorts that were really filled.
5. A pair is resized only when it is a quarter away from its target.

**Crowd book, 20% of equity,** longs and shorts together. Its coins are the 30 that traded most on their middle day (the median) of the 30 days before the month, among perpetuals about 90 days old or older that traded on at least 25 of those days. Stocks, commodities, gold tokens and index contracts are left out by a fixed list in `Exchanges.cs`. Every day, rank them by how many accounts are long for each one short, on average over the last eight hours of the day before.

1. Short the most crowded, buy the least crowded, with smaller positions in coins that swung more over the last seven days.
2. Remove any net dollar position and any net sensitivity to Bitcoin (60-day beta).
3. Close half the distance to the target every two days, so that one odd reading changes little. Changes below 0.25% of the book or 10 USDT are skipped.

**Risk.**

| Rule | Limit |
|---|---|
| Shorts on one exchange | at most half of the router's pairs. A pair counts where it is going, so while one is on its way out there can be five for a day. An exchange that is full or too thin is passed over |
| Margin | two thirds of every short, plus 2% of equity, on each of the three exchanges beside Binance. Money is sent when that is 15% short and taken back when it is 50% over. It arrives 8 hours later and costs 5 USDT |
| Exchange under strain | shorts above three times the exchange's equity are closed, with their coins. Binance, which holds the coins, is not included |
| Thin market | a pair opens only if both markets offer its full size |
| Wild market | the crowd book shrinks to as little as 30% when the average of DVOL and the volatility of its coins taken together over the last seven days passes 60% |
| Collapsing coin | a coin that moves 30% against the crowd book in a day is closed and left alone for 30 days |
| One coin | at most 8% of the crowd book |
| Everything | closed for good 15% below the highest equity |

In the backtest of the whole system the strain rule and the 15% stop never had to act.

**Costs and fills assumed.**

| | |
|---|---|
| Fee, maker and taker alike | Binance perpetuals 0.05%, Binance spot 0.10%, Bybit 0.055%, KuCoin 0.06%, Hyperliquid 0.045% |
| Price | the 8-hour close the decision was made on, plus or minus half the spread. Half the spread is 1% of the coin's usual 8-hour range, at least 0.01% |
| Size on offer | 1% of what traded in those eight hours. The rest of an order is dropped and tried again at the next check |
| Margin | leverage 3 on every exchange: opening a perpetual ties up a third of its value, and an account is liquidated when it falls below 1% of what it holds. Coins are paid for in full |
| Funding | every payment at the rate the exchange published, on the position's value at the last 8-hour close. Cash that is not in use earns nothing |

`backtest.json` overrides no setting: all are the defaults at the top of `Dejavu.cs`. Nothing is random except in the luck test, whose seed is `crowdShuffle`.

## Result

From 2022-04-04 to 2026-12-01, starting with 1,000,000 USDT: 700,000 on Binance and 100,000 on each of the others. The data starts on 2022-02-03, because betas need 60 days first.

| | Whole system | Router only | Router, Binance only | Crowd book only, full size, no stop |
|---|---|---|---|---|
| **A year** | **+5.2%** | +4.1% | +1.7% | +5.7% |
| Largest drawdown | 2.6% | 0.22% | 0.15% | 14.3% |
| Sharpe, daily | 1.92 | 7.80 | 5.98 | 0.49 |
| 2022, from April | +3.5% | +0.1% | -0.1% | +18.0% |
| 2023 | +6.0% | +5.4% | +2.3% | +5.7% |
| 2024 | +12.3% | +10.7% | +5.1% | +8.2% |
| 2025 | +1.5% | +2.3% | +0.6% | -4.1% |
| 2026, to November | +1.2% | +1.0% | -0.1% | +0.2% |

**Choosing the exchange is what pays.** The same rules limited to Binance, with the whole million there, earn 1.7% a year. With four exchanges to choose from they earn 4.1%. When funding is low the router mostly waits: on average 6.7 of its 8 pairs were open in 2024 and 2.8 in 2026.

**The crowd book on its own would have been stopped.** Its column has the 15% stop switched off, to show the whole period. With the stop on, it closes for good on 2024-12-04, at +23.2% in all.

The million became 1,265,832 USDT: +288,511 funding, +31,616 price, -52,716 fees and -1,580 transfer fees, with 316 transfers, 30,700 orders and no liquidation. `verify.py` rebuilds that sum from every fill and it closes to the cent.

> The engine's `summary.txt` differs in three places. It ends at 1,284,353, which leaves out the open positions' loss of 18,521. Its Sharpe is 1.57: it counts 252 days a year and includes the 60 days of waiting, while the 1.92 here counts 365 and starts at the first trade. Its drawdowns are taken at every moment and those here at 00:00 UTC each day: 2.60%, 0.28%, 0.15% and 15.15% for the four columns. Its profit factor of 1.00 leaves funding out.

The router's own Sharpe flatters it. Funding arrives in small steps, and the risks that matter, an exchange failing or withdrawals stopping, are not in any price history.

### Is it luck?

`luck-test.json` runs the crowd book alone at full size, without the stop, 41 times: once as it is and 40 times with each month's crowd readings handed to the wrong coins. Everything else, costs included, stays the same.

| | Return over the period |
|---|---|
| Real readings | **+29.6%** |
| Best of 40 wrong-coin copies | +16.9% |
| Middle copy | -25.8% |

So the ratio does say something about coins. It has not said enough lately: the book is down since the end of 2024, and four years are too few to call its Sharpe different from zero.

### Settings

Each row changes one thing in the whole system.

| Change | A year | Largest drawdown | Setting |
|---|---|---|---|
| As submitted | +5.2% | 2.6% | |
| Fees 2.3 times as high | +3.7% | 2.8% | in each venue, `"feeModel": { "kind": "percent", "rate": 0.0015 }` for Binance and `0.0011` for the others |
| No collapsing-coin rule | +6.0% | 2.5% | `"collapseMove": 0` |
| No shrinking in wild markets | +5.3% | 2.6% | `"calmVolatility": 0` |
| Ten million to start with | +4.1% | 2.6% | starting balances times ten |

The collapsing-coin rule cost money, all of it in 2026, when several small coins crashed and came back. Until then it had earned 1.6 points. It stays because it was fixed before that run, and dropping it afterwards would be choosing the past. Shrinking in wild markets leaves the return as it is and lifts the Sharpe from 1.75 to 1.92.

### What was tried and dropped

This is background from earlier research, which is not part of this folder.

| Idea | Why it is not here |
|---|---|
| Predicting the direction of BTC or ETH | 63 tests; none held up on 2025-2026 |
| Hedging more when leverage is crowded | no better than a constant hedge |
| Long one exchange's perpetual, short another's | under 1% a year after costs |
| Selling options volatility | paid in 2022-2024, no longer clearly |
| Sixteen coins chosen today for the crowd book | an early version made 17.5% a year on them in 2022-2024, and 6.6% on the coins that were large at the time, dead ones included |

## Run it

Engine commit `0cc833d` (1.0.1), .NET SDK 10.0.405. Run from the repository root. No key is needed. On Windows write `python` for `python3`.

```sh
dotnet build examples/community/penguinpecker-dejavu/Dejavu.csproj -c Release -o ./plugins/dejavu
dotnet run --file examples/community/penguinpecker-dejavu/Fetch.cs -- data/dejavu
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./plugins backtest --config examples/community/penguinpecker-dejavu/backtest.json --output ./reports
python3 examples/community/penguinpecker-dejavu/verify.py reports/dejavu/result.json
```

| Step | Takes | Ends with |
|---|---|---|
| Fetch | about 20 minutes, nearly all of it waiting for Hyperliquid's request limit | `Total: 393981 quotes, 628788 funding rates, 446786 readings` and `sha256 c92abf07186ba50c3a8469a444b001a2cf2923d399732bc7260f3276d5720a0c` |
| Backtest | about a minute and 3.4 GB of memory; the report is about 230 MB | |
| Verify | a few seconds | `sha256 a8574abc16c76193cca371ef6822078e1442f52f6ba23bc4691e9761ab6469e4` |

The first checksum covers every price, payment and reading in the catalog, the second the whole result except its three wall-clock fields. Both were made on macOS with an Apple processor. If only the second differs elsewhere, compare the printed figures. If the fetch is cut off, run it again; the slow answers are kept in `data/dejavu.answers`. Bybit refuses visitors from some countries, and then the fetch cannot finish.

The committed `result.json` is a shortened copy, because the full one is too large for GitHub. It keeps one equity value a day, the one at 00:00 UTC, and the last one of the run, empties the long lists (`orders`, `fills`, `positions`, `accounts`, `funding`, `moduleCharges`) and leaves everything else as the engine wrote it. In it you can check the final 1,265,832 USDT, the 30,700 orders, the 52,716 USDT of fees and the 2.6% drawdown. `verify.py` needs the full one.

The other columns come from a copy of `backtest.json` with another `runId` and these settings in the strategy's `payload`:

| Column | Settings |
|---|---|
| Router only | `"crowdShare": 0` |
| Router, Binance only | `"crowdShare": 0, "venues": ["BINANCE"], "venueCap": 1`, and starting balances of `1000000 USDT` on Binance and `0 USDT` on the others |
| Crowd book only | `"routerShare": 0, "crowdShare": 1, "stopDrawdown": 0.99` |

The luck test takes six minutes or more and up to 12 GB of memory; a lower `maxParallel` in the file needs less. Run 0 is the real one:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --log-level Error --plugins ./plugins backtest --config examples/community/penguinpecker-dejavu/luck-test.json
```

**Data.** Prices, funding and account ratios for Binance come from its public archive at data.binance.vision, which still holds dead contracts. The rest comes from the public interfaces of Bybit, KuCoin, Hyperliquid and Deribit. `Fetch.cs` ranks the coins of each month using only the 30 days before it. The account ratio and DVOL are stored as candles on venues that cannot be traded, `CROWD` and `DERIBIT`, and closed prices on a third, `CLOSES`, so the engine releases them in time order like any price.

## Live, on paper

`Paper.cs` runs the same strategy class on live prices from all four exchanges. It picks this month's 30 coins, asks for the last 60 days, takes the decision that was due last, and goes on from there. No key is needed and none is read.

```sh
dotnet run --file examples/community/penguinpecker-dejavu/Paper.cs -- ./paper
```

Stop it with Ctrl+C. Started again with the same directory it goes on where it was, also after a crash, and books the funding that came due meanwhile, up to seven days back. A new month's coins are picked up without a restart by hand; those that left the list are sold over the following days. `status-2026-12.jsonl` in that directory, one file a month, gets a line a minute.

| File | What it does |
|---|---|
| `Dejavu.cs` | the strategy, the same for both |
| `Exchanges.cs` | asks the exchanges' public interfaces, for the catalog and for the live feed alike |
| `Feed.cs` | publishes live what the catalog holds: closed prices, funding that was paid, the account ratio, DVOL |
| `PaperExchange.cs` | the engine's simulated exchange on live prices, with an account that survives a restart |
| `Treasury.cs` | moves cash between simulated exchanges |

The engine has a paper exchange of its own. This entry brings another for two reasons. The engine's cannot send money to a second one. And it books every funding update it sees as a payment, while the exchanges stream a forecast, some of them every second; the feed here publishes a payment only once it has been made.

What was seen on 24 December 2026, with a pretend million:

- With the submitted settings two pairs opened, BTC and ETH, both on KuCoin, and 30 positions of the crowd book on Binance. To try the other exchanges, two short runs with the entry limit removed opened pairs on Binance, Bybit and Hyperliquid too. Every short was matched by coins to within one lot.
- At the 16:00 UTC close all 62 closed prices came in, and the 8-hour check ran 82 seconds after it. The transfers asked for at the first decision were booked: Bybit and Hyperliquid went from 100,000 to 20,000 each, the 2% they keep, and the money arrived on Binance and KuCoin less 5 USDT a transfer.
- Funding booked from 16:00 to 18:00 came to 12.208 USDT on KuCoin and 21.957 on Binance. Worked out apart from the exchanges' published rates it is 12.195 and 22.394. Binance charges on its own mark price, the account on the middle of bid and ask. Three quarters of the gap is one small coin whose mark price stood 1 to 2% above where it traded.
- Killed without warning, it came back with the same positions and the same cash to the cent, and moved nothing twice. Frozen for twelve minutes, it reconnected by itself and sent no order at an old price.
- For the last six days of November the live feed and the catalog agree on all 1,296 prices and volumes and 1,576 payments of the router's coins. The 150 account ratios of five days agree within 0.2%, and so do the 30 coins of the month.
- Deribit had switched DVOL off for part of that day. The strategy then goes by the coins' own swings alone.
- Not seen live by then: a daily decision at its own hour, and a pair that closes or moves. Those rest on the backtest and the tests.

Binance's futures stream dropped between once in seven minutes and four times a minute, and came back by itself each time. On a computer busy with other work the engine also fell behind, and prices came up to 45 seconds late. The strategy therefore waits, for ten minutes at most, while Binance's Bitcoin price is more than three seconds old.

## Tests

```sh
dotnet test examples/community/penguinpecker-dejavu/tests
```

76 tests, about a minute, no network. They come in three groups:

- **The rules,** in the real engine on a made-up market where the right answer is known. It shorts where shorts are paid most, matches every short with coins, and stops at 15%. One test changes everything after a day and checks that nothing before it moves.
- **What goes wrong live,** with the real strategy and paper accounts on a clock the test moves: a crash in the middle of a transfer, a computer that sleeps through midnight, an exchange that falls silent, prices or history that never come, a coin that is delisted while held.
- **The parts:** the feed, the request limits, the accounts. A few of these wait in real time.

Each rule was also broken on purpose, to see a test fail.

## Limits

- **This is not an out-of-sample test.** The signals and most settings were chosen on 2022-2024, but 2025-2026 had been looked at before the final design. The collapsing-coin rule was written after seeing what LUNA did to an earlier version.
- The router's eight coins were picked today. They are hedged, so a coin's price matters little, but a contract that dies with a pair open would hurt.
- Orders fill at the close the decision was made on. No order book was recorded, so spread and size are a model. Doubling every spread, a change to `half` in `Fetch.cs`, takes about 0.8 points a year.
- In a thin market one leg can fill late. In the router-only run 7 of 467 rounds of orders left more than 1,000 USDT unmatched until the next check, 32,039 at worst.
- A dead coin is closed at its last price, up to the size on offer there.
- Hyperliquid settles in USDC, counted here as USDT with no conversion cost.
- Transfers between exchanges exist only in the simulation. With real money somebody has to make them.
- Money is counted in decimals throughout. The statistics on returns, volatility, beta and rank weights, use floating point and become decimal before an order is sized.
- It has traded live prices with paper money, never real money, and for hours, not months. Give it accounts of its own if you change that.
- Live, it needs a computer that stays on. What it misses while off or asleep it makes up for when it is back, at the prices of that moment. It runs on with one exchange missing, but it cannot start without all four, and every new month is a start.
- A payment that an exchange corrects afterwards stays booked as it was first published.
