# Homemade call

Every Monday this strategy makes itself an eight-week call option on BTC and another on ETH, using nothing but spot trades. Each one is a **ticket** with a budget of 250 USDT, which is about the most it can lose. It needs no options market, no borrowing and no forecast.

On Binance hourly candles from January 2020 to November 2026, 100,000 USDT became **161,170.18 USDT** after costs of 0.15% a side, which is 7.1% a year. The deepest fall on the way was 7.32%. Of 706 tickets, 225 made 422 USDT on average, 340 lost 100 on average, and 141 did neither. The worst one lost 256.87.

![Scatter chart of 690 tickets. When the coin fell or stood still, the losses stop at a dashed line at 250 USDT. When it rose, results reach up to 3,038 USDT.](payoff.svg)

## The idea

A call option pays when the price rises above its strike, and costs a known premium when it does not. You can make one yourself: hold `slope × (price − strike)` coins while the price is above the strike, hold none below it, and keep trading back to that line.

If you could do that at every price for free, you would earn a payoff of `½ × slope × (price − strike)²`. Real trades come in steps, and each comes a little late. After a move of `d`, up or down, the ticket is `½ × slope × d²` behind the free version, plus the fee. What it has fallen behind so far is what the option has cost, its **premium**. That gives the strategy its two rules:

- **Size.** The cost depends on how much the price moves and not on where it goes, so it can be planned. If the next 56 days bring the same squared moves as the last 56, a slope of `2 × 250 / (their sum)` costs about 250 USDT. It costs less when the price spends time below the strike, where the ticket holds nothing.
- **Exit.** A ticket has its payoff less its premium, and a payoff is never negative. A ticket sold when its premium reaches 250 USDT has therefore lost 250 at most, whatever the price did.

A ticket makes money when the coin travels far in eight weeks compared with the small moves on the way. So this is a bet on trends whose stop counts money spent instead of price.

Here is the BTC ticket struck at 78,430.00 on 7 April 2025. Its orders in `result.json` are `BTCUSDT-250407-1` to `-7`. Payoff less cost is what the ticket has made so far, in USDT.

| Close (UTC) | Price | Order | Coins held | Payoff | Cost so far |
| --- | ---: | --- | ---: | ---: | ---: |
| 9 April 21:00 | 83,204.00 | buy 0.00785 | 0.00785 | 18.76 | 19.74 |
| 21 April 15:00 | 88,208.37 | buy 0.00824 | 0.01609 | 78.69 | 41.48 |
| 22 April 22:00 | 93,039.99 | buy 0.00795 | 0.02404 | 175.67 | 61.83 |
| 2 May 15:00 | 97,748.40 | buy 0.00775 | 0.03179 | 307.15 | 81.25 |
| 8 May 21:00 | 102,607.80 | buy 0.00800 | 0.03979 | 481.10 | 101.96 |
| 21 May 05:00 | 107,287.00 | buy 0.00770 | 0.04749 | 685.34 | 121.25 |
| 2 June 00:00 | 105,642.93 | sell 0.04749 | 0 | 609.48 | 130.98 |

Its eight weeks were over on 2 June. It had made 478.49 USDT.

## The rules

**Market.** Binance spot BTCUSDT and ETHUSDT, hourly candles. One instance of the strategy trades each coin with the same settings, and both share one cash account of 100,000 USDT. It only buys coins it can pay for and only sells coins it holds.

**Entry.** Weeks start on Monday at 00:00 UTC. At the first close of a new week, once 56 days of hourly moves (1,344) are known, a ticket is struck at that close, `P`:

- `S` is the sum of the last 1,344 squared moves, each `(close / previous close − 1)²`.
- The slope is `2 × budget / (P² × S)` coins for every USDT above `P`.
- The holding stops growing at `mostValue / P` coins.
- A step is `step × P × √(S / 56)`, which is two typical days' moves.

Striking a ticket buys nothing yet.

**Looking after a ticket.** At every later close, the first of these that applies:

1. **Time.** 56 days have passed: sell everything.
2. **Budget.** The premium plus the fee for selling everything has reached 250 USDT: sell everything. The fee is taken at the rate of the ticket's last trade. The premium is the payoff less what the ticket really has:
   - The payoff is `½ × slope × (close − P)²` above `P` and 0 below it. Past the price where the holding stops growing, it rises by that many coins for every further USDT.
   - The ticket has its coins at this close, plus what its sales brought in, less what its purchases and all its fees cost.
3. **Step.** The close is at least one step from the price where the ticket was last put right, which is the strike to begin with: trade to `slope × (close − P)` coins, but no fewer than 0 and no more than the most it may hold, rounded down to the lot (0.00001 BTC or 0.0001 ETH). If that is what it holds already, only the price it was put right at changes. A target worth less than 10 USDT counts as 0, and a change worth less than 10 USDT waits for a later close.

**Orders.** Every order is an immediate-or-cancel limit order 0.1% beyond the close. Whatever does not fill is cancelled, and the next close tries again. When the strategy is stopped, it sells every ticket at the market.

**Risk.** A ticket risks 250 USDT, however large the account has become. No more than eight tickets a coin are alive at once, so together they can lose about 4,000 USDT from where they started. The 6,250 USDT limit on a ticket's coins is the starting balance divided by those sixteen tickets.

| Setting in `backtest.json` | Value | Meaning |
| --- | ---: | --- |
| `budget` | 250 | What a ticket may lose, fees included, in USDT |
| `mostValue` | 6,250 | The most coins a ticket may hold, as their value at its strike |
| `days` | 56 | How long a ticket lives, and how far back the moves that size it are counted |
| `step` | 2 | How far the price moves between two trades, in typical days' moves |
| `collar` | 0.001 | How far beyond the close an order may fill |
| `smallestOrder` | 10 | The smallest order worth sending, in USDT |

## Run it

From the repository root, with the .NET 10 SDK:

```sh
dotnet run --project examples/community/rohanjain1648-homemade-call -- fetch ./data/homemade-call
dotnet run --project src/Bytex.Cli -- --plugins examples/community/rohanjain1648-homemade-call/bin/Debug/net10.0 backtest --config examples/community/rohanjain1648-homemade-call/backtest.json --output ./reports
```

The first command builds the strategy, downloads 166 monthly archives (7 MB) from [Binance's public data](https://data.binance.vision/?prefix=data/spot/monthly/klines/), checks each one against [`archives.sha256`](archives.sha256) and writes the candles into a catalog under `data/`, which git ignores. The second runs the backtest, which takes about four seconds once it is built, and writes `reports/homemade-call/result.json`.

Then check it, with Python 3.9 or later and nothing to install:

```sh
python examples/community/rohanjain1648-homemade-call/verify.py ./data/homemade-call/archives ./reports/homemade-call/result.json
python examples/community/rohanjain1648-homemade-call/compare.py ./data/homemade-call/archives ./reports/homemade-call/result.json
dotnet test examples/community/rohanjain1648-homemade-call/tests
```

- `verify.py` works the whole run out again from the archives and the rules above, without the Engine or the strategy's code. It compares the time, side, size and price of all 4,240 orders and the final profit, and prints the ticket and yearly figures below. With a third argument it draws the chart.
- `compare.py` prints the comparison with simpler rules.
- The tests cover the ticket's arithmetic against figures worked out by hand, and the strategy inside the Engine: partial fills, fees taken in coins, the budget, the eight weeks and the stop.

### Assumptions

- **Engine:** commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, SDK 10.0.405.
- **Data:** 60,593 hourly candles a coin, closing 1 January 2020 01:00 to 1 December 2026 00:00 UTC. Binance's archives lack 31 hours for each coin, and nothing was filled in.
- **Costs:** 0.15% of every trade, charged as a fee. That is Binance's standard 0.10% taker fee plus 0.05% for spread and slippage.
- **Fills:** every order filled in full at the hourly close, except the last orders. Those are the market orders sent when the run ends, which the Engine fills halfway between the close and the candle's low.
- **Seed:** none. Nothing in the run is random.

### Figures to check

| In `result.json` | Value |
| --- | ---: |
| `totalOrders`, all filled | 4,240 |
| `iterations` | 121,186 |
| `currencies[0].endingBalance` | 161,170.18302648 USDT |
| `currencies[0].totalPnl` | 61,170.18302648 USDT (61.17%) |
| `currencies[0].totalCommissions` | 5,759.29703552 USDT |
| `currencies[0].maxDrawdown` | 11,668.50698565 USDT (7.32%) |
| `currencies[0].sharpeRatio`, `sortinoRatio` | 0.90, 1.47 |
| `totalPositions` | 109 |

The account nets all tickets of a coin into one position. Win rates and expectancy in the result are therefore about those 109 positions. For tickets, use `verify.py`.

## How it did

**By how a ticket ended**, in USDT:

| | Tickets | Made money | Average | Worst | Best | Sum |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Never traded | 141 | 0 | 0 | 0 | 0 | 0 |
| Ran out of budget | 186 | 125 | 251 | −256.87 | 1,888 | 46,666 |
| Sold after eight weeks | 375 | 100 | 39 | −244.67 | 3,038 | 14,644 |
| Sold when the run ended | 4 | 0 | −35 | −84.80 | −1 | −141 |
| All | 706 | 225 | 87 | −256.87 | 3,038 | 61,170 |

Running out of budget is not the same as losing. A coin that climbs a long way also moves a lot, and that uses up the budget while the payoff grows. The profit is concentrated: the 20 best tickets made 34,130 USDT together.

**By year:** 2020 +23,912, 2021 +8,040, 2022 −5,238, 2023 +12,020, 2024 +17,533, 2025 +3,125, 2026 to November +1,778.

**Against simpler rules that took the same risk.** Each rule puts half of a fixed share of the account into each coin, rebalances every Monday and pays the same 0.15%. The share is set so that daily returns varied as much as the strategy's, 6.7% a year. Falls are measured on daily closes.

| | Share | 2020–2023: profit | Sharpe | Fall | 2024–2026: profit | Sharpe | Fall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Homemade call** | | 38,734 | 1.21 | −6.3% | 22,436 | 0.84 | −4.5% |
| Hold | 10.3% | 35,325 | 1.05 | −12.1% | 6,068 | 0.30 | −8.4% |
| Hold a coin that rose in 56 days | 14.2% | 47,314 | 1.30 | −9.7% | 15,437 | 0.70 | −6.2% |
| Hold a coin that rose in 28 days | 14.8% | 69,048 | 1.75 | −6.3% | 26,403 | 1.00 | −5.4% |
| Hold with the whole account | 100% | 699,123 | 1.09 | −76.3% | 58,725 | 0.32 | −60.1% |

The strategy did better than holding at the same risk in both periods, with smaller falls. A plain 28-day trend rule earned more in both. What a ticket adds is not extra return but a loss that is agreed before the first trade.

**With other costs**, changing only `rate` in `backtest.json`:

| Cost a side | 0.05% | 0.10% | **0.15%** | 0.20% | 0.30% | 0.40% | 0.50% |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Profit, USDT | 69,649 | 65,338 | **61,170** | 57,731 | 50,104 | 44,997 | 41,917 |

## How the rules were chosen

They were chosen on candles before 2024 and committed, together with this `backtest.json`, before the later candles were run. That commit is the first in this pull request, and nothing in the strategy changed after it. The trials on 2020–2023, made with a quick model of the rules in Python, covered lives of 14 to 56 days, steps of 0.5 to 3, several intervals between tickets and two budgets. All of them were profitable in total at 0.15%.

- **56 days** was chosen because eight overlapping tickets depend least on the day they start. It also earned the most per ticket.
- **A step of 2** earned about the same as a step of 1 with a third of the orders, and more when costs were high.
- **Monday** was fixed before the other weekdays were tried. With 28-day tickets it turned out to be the worst of the seven.

## Limits

- **A jump can pass the budget.** The budget is checked once an hour. Five of the 706 tickets lost more than 250 USDT, the worst by 6.87. A fall of 20% within one hour could cost a ticket another 500 to 1,100. This data has such an hour, on 12 March 2020, but no ticket held coins then, so the run does not show how one would have ended.
- **The budget does not protect profits.** It limits what a ticket loses from its start, not what it gives back from its best point. That is how the account fell 7.32% while no ticket lost much more than 250 USDT.
- **It needs trends.** In 2022 the tickets lost 5,238 USDT. In a flat market with large daily moves, two tickets a week can use up their budgets.
- **The fills are assumed.** A real order goes out just after the close and meets the book as it is then. The table of costs shows how much room there is.
- **A live node starts slowly.** The strategy does not ask for past candles, so its first ticket comes after 56 days. It keeps its tickets in memory, and stopping it sells them.
- **Fees must be paid in USDT or in the coin.** A fee paid in a third currency such as BNB would be counted as if it were USDT.
