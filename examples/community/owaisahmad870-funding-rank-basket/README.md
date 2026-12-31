# Funding rank basket

A market-neutral basket over 30 perpetuals. Every Monday it goes long the six with the lowest average funding and short the six with the highest, in equal dollar amounts.

**The idea.** Funding is what one side of a perpetual pays the other to stay in the trade. High funding means buyers are crowded and pay for it. Holding both ends of the ranking collects that spread while the market's direction largely cancels out.

**What to expect.** The rule earned +198% in 2021-2022, a period it had never been tried on, and +26% in the four years since. The recent part is thin: the average week since 2023 is not statistically different from zero (t = 0.78), and all of its profit is funding collected, not price gains. Treat it as a weak carry edge today. Engine 1.0.1 and later assume much costlier fills, and there it loses heavily in both periods (see below).

| | |
|---|---|
| Market | 30 Binance USD-M perpetuals per period, listed in `Fetch.cs` |
| Input | daily candles and every funding settlement |
| Trades | Mondays, 00:01 UTC, market orders |
| Language | C# (`FundingRankBasket.cs`) |

## Rules

1. Average each contract's funding settlements over the seven days before Monday 00:00 UTC. The midnight settlement itself is not used.
2. Rank the contracts whose Sunday candle has closed. A delisted contract has none, so it leaves the ranking.
3. Long the lowest six, short the highest six. Each position is 1/12 of equity, so long plus short equals equity.
4. Trade only the difference from the current positions, reductions first. Close anything that left the basket.

**Risk.** Gross exposure is capped at 1x equity and reset weekly. Twelve positions limit what one coin can do. There is no stop: a short that rallies is cut back at the next Monday, not before. The first rebalance waits for a full seven days of funding, also after a restart.

## Result

Each period starts with 100,000 USDT. Every fill pays a 0.05% taker fee, funding is paid or received at every settlement, and no order was rejected.

| | 2021-2022, out of sample | 2023-2026 |
|---|---|---|
| Dates | 2021-01-04 to 2022-12-26 | 2023-01-02 to 2026-12-14 |
| **Strategy** | **+197.7%** (297,666.17 USDT) | **+25.8%** (125,818.50 USDT) |
| Equal-weight buy and hold of the same 30 | -7.3% | -5.7% |
| From price / funding / fees, USDT | +166,339 / +42,104 / -10,777 | -2,734 / +38,791 / -10,238 |
| Average week | +1.12% (t = 3.42) | +0.15% (t = 0.78) |
| Worst week | -10.6% | -11.4% |
| Largest weekly drawdown | 15.2% (buy and hold 84.9%) | 33.9% (buy and hold 74.7%) |
| Orders | 1,783 | 3,452 |

By year: 2021 +97.2%, 2022 +51.0%, 2023 +0.7%, 2024 +7.4%, 2025 +2.3%, 2026 +13.7%. March and April 2021 had the five best weeks of the first period.

**Why 2021-2022 counts as out of sample.** The rule was written down before any run, but the author had already seen funding rankings work on data from 2023 onwards. So 2023-2026 is not a clean test. 2021-2022 had not been looked at; it was run once, after everything was fixed, and nothing was changed afterwards.

The worst weeks of both periods, from 2021-02-08 and 2024-02-26, were broad altcoin rallies against the shorts.

> The summary in `result.json` shows a loss of 12,972 USDT and a 42.8% drawdown because the P&L of engines before 1.0.1 leaves funding out (issue #64). `endingBalance` includes it. `verify.py` adds funding back where it is missing and prints the strategy's figures above.

### On engine 1.0.1 and later

The figures above come from engine commit `a0e400c`, which fills at the last close. Since 1.0.1 the engine fills a market order sent on a candle close halfway from that close to the candle's high (buy) or low (sell). On daily candles that is a large cost on every trade. Same code, data and settings on 1.0.3:

| | 2021-2022 | 2023-2026 |
|---|---|---|
| **Strategy** | **-72.0%** (27,973.14 USDT) | **-94.3%** (5,720.10 USDT) |
| From price / funding / fees, USDT | -84,375 / +15,019 / -2,671 | -104,150 / +13,091 / -3,220 |
| Average week | -1.16% (t = -3.23) | -1.34% (t = -6.99) |
| Worst week | -15.6% | -12.2% |
| Largest weekly drawdown | 73.1% | 95.0% |

The basket trades every Monday and earns little per trade, so it does not survive that cost.

The truth depends on how close to the daily close the orders can really be filled, which daily candles cannot show.

### Settings that were tried

These are all nine settings of this code that were run, as 2023-2024 / 2025-2026 returns. The default is 7 days, 6 per side. No other setting was run on 2021-2022.

| Funding lookback | 4 per side | 6 per side | 10 per side |
|---|---|---|---|
| 7 days | +10.7% / +24.0% | **+8.2% / +16.3%** | -8.7% / +2.4% |
| 14 days | +11.8% / +15.4% | +29.6% / +37.2% | +1.4% / +22.9% |
| 28 days | +3.9% / +15.1% | +3.2% / +17.0% | -8.9% / +8.8% |

14 days with six per side looks best, but its lead over the default on 2023-2024 was within noise (t = 1.39), so the default stayed. Picking the best of nine after the fact would overstate what to expect. Nine inverse-volatility versions were also tested in a separate Python study, and none did better by a clear margin.

## Limits

- Each period's 30 contracts are the most traded of the six months before it, so nothing from the test period picks them. Contracts delisted later are included and kept until their last candle. The choice was checked against Binance's file archive, which still holds coins the API has dropped, and came out the same.
- Fills use the last daily close with no slippage. A position in a delisted contract closes at its last traded price, which is kinder than a real delisting.
- Contract steps and fees are frozen in `Fetch.cs`. Real fees depend on the account.
- Tested in backtest only, not in sandbox or live.

## Run it

Engine commit `a0e400c` (0.11.0) for the main figures, 1.0.3 for the second table; .NET SDK 10.0.405. Run from the repository root. The data comes from Binance's public endpoints and needs no key; each fetch takes about three minutes. If one is cut off, run it again. Keep it outside `examples/`, where the test suite would read it.

```sh
DIR=examples/community/owaisahmad870-funding-rank-basket
dotnet build $DIR/FundingRankBasket.csproj -c Release -o ./plugins
dotnet run --file $DIR/Fetch.cs -- 2023 data/funding-rank-basket
dotnet run --file $DIR/Fetch.cs -- 2021 data/funding-rank-basket-2021
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest-2021.json --output ./reports
python $DIR/verify.py reports/funding-rank-basket/result.json
python $DIR/verify.py reports/funding-rank-basket-2021/result.json
```

The last line of each check is a checksum of the result without its three wall-clock fields:

| Period | Data fetched | Checksum on `a0e400c` | Checksum on 1.0.3 |
|---|---|---|---|
| 2023-2026 | 39759 bars, 132158 funding rates | `b0e457c970cb43869e51076b80bee048abe2ba9557afcbca595f835bb8feb95b` | `84dcea083dbf0dbca1ed541b57cfe1effcc5eff5fbbff19a4d8efa29f9a9a502` |
| 2021-2022 | 21990 bars, 65790 funding rates | `0c994d729130b2b3cb7bbc817a4504bd9b19a0eccefb9313a8749ac89b4e0222` | `c0039fb4b8ef17cbd3fd9ba1779cf446c08baec708696392e941ee29827970d2` |

A full result file is up to 30 MB, mostly one row per account update and funding payment. The committed `result.json`, for 2023-2026 on `a0e400c`, leaves the long lists empty (`equityCurves`, `orders`, `fills`, `positions`, `accounts`, `funding`) and keeps everything else as the engine wrote it. The 2021-2022 run is covered by its checksum. To try another setting, change `lookbackDays` or `perSide` in the configuration.
