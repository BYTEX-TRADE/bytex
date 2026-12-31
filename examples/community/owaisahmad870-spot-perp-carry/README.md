# Spot-perpetual carry

Buys a coin and shorts the same number of coins of its perpetual. Price moves cancel, and what is left is the funding that longs pay shorts. Up to ten coins at once, chosen from 30.

**The idea.** When many traders want leveraged longs, the perpetual's funding rate goes up and shorts are paid for taking the other side. Holding the coin itself against that short removes the bet on price.

**What to expect.** It pays when the market is crowded with longs and almost nothing when it is not: +73.9% in 2021, +23.3% in 2024, but +1.4% in 2022 and about +0.4% a year in 2025 and 2026. That last figure is less than a savings account. The risk it keeps is a contract being delisted while the pair is open, which caused its worst day, -2.6%. Engine 1.0.1 and later assume much costlier fills, and there it loses in both periods (see below).

| | |
|---|---|
| Market | 30 Binance coins per period, spot and USD-M perpetual, listed in `Fetch.cs` |
| Input | daily candles of both markets and every funding settlement |
| Trades | Mondays, 00:01 UTC, market orders; a broken hedge is closed on any day |
| Language | C# (`SpotPerpCarry.cs`) |

## Rules

Every Monday, for each coin, add up the funding rates of the last seven days.

1. **Close** a pair whose sum is below zero: the short now pays.
2. **Open** pairs where four weeks at that rate would pay more than 0.30%, the cost of buying and selling both legs. The highest sums go first, up to ten pairs. Each leg is 8% of equity.
3. **Hold** everything else. Pairs are not resized, because both legs grow and shrink together.

**Risk.** Every day, a pair is closed if either market printed no candle or the two legs do not match. There is no price stop, since the legs offset each other. A new pair waits for a full seven days of funding, also after a restart.

## Result

Each period starts with 100,000 USDT. Every fill pays the taker fee, 0.10% on spot and 0.05% on the perpetual. Funding is paid or received at every settlement. No order was rejected, nothing was liquidated, and no day ended with one leg open.

| | 2021-2022 | 2023-2026 |
|---|---|---|
| Dates | 2021-01-04 to 2022-12-26 | 2023-01-02 to 2026-12-14 |
| **Strategy** | **+76.4%** (176,360.08 USDT) | **+38.0%** (138,023.61 USDT) |
| Equal-weight buy and hold of the same 30 | -7.0% | -8.8% |
| From price / funding / fees, USDT | +238 / +79,811 / -3,690 | -3,155 / +44,522 / -3,343 |
| Worst week | -0.8% | -2.1% |
| Largest weekly drawdown | 0.9% (buy and hold, daily: 85.2%) | 2.1% (buy and hold, daily: 76.1%) |
| Pairs opened | 97 | 109 |

By year: 2021 +73.9%, 2022 +1.4%, 2023 +11.0%, 2024 +23.3%, 2025 +0.4%, 2026 +0.4%.

**This is not an out-of-sample test.** The rule and its numbers were written down before the first run, each period was run once, and no other setting was tried. But the author had already studied funding on these coins and dates for another strategy, so high funding in 2021 and 2024 was no surprise.

**The worst week.** FTM's perpetual stopped trading on 2025-01-07. The strategy saw the missing candle a day later and sold the coin 12% lower, with nothing left to offset it. Venues announce delistings in advance; the strategy does not read announcements.

> The summary in `result.json` shows a loss of 6,498 USDT and a 6.4% drawdown because the P&L of engines before 1.0.1 leaves funding out (issue #64). `endingBalance` includes it. `verify.py` adds funding back where it is missing and prints the strategy's figures above.

### On engine 1.0.1 and later

The figures above come from engine commit `a0e400c`, which fills at the last close. Since 1.0.1 the engine fills a market order sent on a candle close halfway from that close to the candle's high (buy) or low (sell). On daily candles that is a large cost on every trade. Same code, data and settings on 1.0.3:

| | 2021-2022 | 2023-2026 |
|---|---|---|
| **Strategy** | **-13.0%** (86,984.58 USDT) | **-24.4%** (75,604.31 USDT) |
| From price / funding / fees, USDT | -83,608 / +72,991 / -2,398 | -63,001 / +41,159 / -2,554 |
| Worst week | -17.6% | -3.6% |
| Largest weekly drawdown | 41.5% | 37.3% |
| Pairs opened | 97 | 109 |

Both legs pay that cost, when a pair opens and again when it closes, and it is more than the funding collected.

The truth depends on how close to the daily close the orders can really be filled, which daily candles cannot show.

## Limits

- **One account holds both legs.** The backtest counts gains on the coin against losses on the short, as a portfolio-margin account does. With separate spot and futures wallets, a strong rally would need coins moved to the futures side to avoid a liquidation.
- Fills use the last daily close of each market, with no slippage and no delay between the legs.
- Each period's 30 coins are the most traded perpetuals of the six months before it, so nothing from the test period picks them. Coins delisted later are included.
- Price steps and fees are frozen in `Fetch.cs`. Real fees depend on the account.
- Tested in backtest only, not in sandbox or live.

## Run it

Engine commit `a0e400c` (0.11.0) for the main figures, 1.0.3 for the second table; .NET SDK 10.0.405. Run from the repository root. The data comes from Binance's public endpoints and needs no key; each fetch takes about three minutes. If one is cut off, run it again. Keep it outside `examples/`, where the test suite would read it.

```sh
DIR=examples/community/owaisahmad870-spot-perp-carry
dotnet build $DIR/SpotPerpCarry.csproj -c Release -o ./plugins
dotnet run --file $DIR/Fetch.cs -- 2023 data/spot-perp-carry
dotnet run --file $DIR/Fetch.cs -- 2021 data/spot-perp-carry-2021
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest-2021.json --output ./reports
python $DIR/verify.py reports/spot-perp-carry/result.json
python $DIR/verify.py reports/spot-perp-carry-2021/result.json
```

The last line of each check is a checksum of the result without its three wall-clock fields:

| Period | Data fetched | Checksum on `a0e400c` | Checksum on 1.0.3 |
|---|---|---|---|
| 2023-2026 | 79549 bars, 132158 funding rates | `09045e133d097a21a105aea6ccbac7f833b0fd9653e8cd52bc6254c207dd6795` | `c39677998918c15223a1fabe46622ae626f61f75761d2df805a049d8fce88f19` |
| 2021-2022 | 43980 bars, 65790 funding rates | `c939bda6a3ac02596d3c4ea77007326872492380d8405fb299757807c683bf79` | `7ccab5f178b029c8fe85c6450c51c8e93807e749bc5192ca7257d1fec33224f7` |

The committed `result.json`, for 2023-2026 on `a0e400c`, leaves the long lists empty (`equityCurves`, `orders`, `fills`, `positions`, `accounts`, `funding`) and keeps everything else as the engine wrote it. The 2021-2022 run is covered by its checksum. The settings are in the configuration: `maxPairs`, `legShare`, `roundTripCost` and `paybackWeeks`.
