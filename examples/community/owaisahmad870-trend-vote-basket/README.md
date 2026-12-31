# Trend vote basket

Follows the trend of 30 Binance perpetuals at once, long and short. Each coin is compared only with its own past: it is bought when its price is higher than 30, 60 and 90 days ago, and shorted when it is lower than all three.

**What to expect.** Many small losses, a few large wins, and deep drawdowns. It made +49.8% in 2021-2022 and +60.5% in 2023-2026, but lost 45% from its peak in 2021 and 27% in 2025, and had not recovered either loss when the test ended. The weekly returns are too uneven to call this a proven edge (t = 0.95 and 1.14). Engine 1.0.1 and later assume much costlier fills, and there it makes +16.0% and +2.1% (see below).

**The idea.** Prices that have risen for months have tended to keep rising, and the same for falls. Moskowitz, Ooi and Pedersen described this for futures in "Time series momentum" (2012). The idea is theirs; the three votes, the exit and the sizing here are the author's own round numbers.

| | |
|---|---|
| Market | 30 Binance USD-M perpetuals per period, listed in `Fetch.cs` |
| Input | daily candles and every funding settlement |
| Trades | once a day, 00:01 UTC, market orders |
| Language | C# (`TrendVoteBasket.cs`) |

## Rules

Every day, each coin casts three votes: is its close above or below the close 30, 60 and 90 days ago?

1. **Open** a long when all three say up, or a short when all three say down.
2. **Close** when at least two votes are against the position. If all three are, the opposite position opens at once.
3. **Hold** otherwise. Positions are not resized.

**Size.** An average day's move in the coin, over the last 30 days, should be worth 0.05% of the account. No position is larger than 1/30 of the account when it opens, so opening all 30 uses no leverage.

**Risk.** There is no price stop; the votes are the exit. A contract that printed no candle is closed at its last price, as happens after a delisting. A coin needs 91 daily closes in a row before it can trade, also after a restart.

## Result

Each period starts with 100,000 USDT. Every fill pays the 0.05% taker fee, and funding is paid or received at every settlement. No order was rejected and nothing was liquidated.

| | 2021-2022 | 2023-2026 |
|---|---|---|
| Dates | 2021-01-01 to 2023-01-01 | 2023-01-01 to 2026-12-14 |
| **Strategy** | **+49.8%** (149,771.79 USDT) | **+60.5%** (160,514.25 USDT) |
| **Largest daily drawdown** | **45.1%** (2021-05-07 to 2021-11-19) | **27.5%** (2024-12-09 to 2025-11-11) |
| Equal-weight buy and hold of the same 30 | -0.8%, drawdown 85.4% | -6.3%, drawdown 75.7% |
| From price / funding / fees, USDT | +83,158 / -32,401 / -985 | +73,624 / -11,126 / -1,983 |
| Price profit of longs / shorts, USDT | +61,446 / +21,712 | +45,632 / +27,992 |
| Worst week | -22.5% | -14.8% |
| Positions, share won | 471, 35% | 875, 37% |
| Average win / loss, USDT | 930 / 230 | 593 / 218 |

By year: 2021 +41.7%, 2022 +5.7%, 2023 +10.6%, 2024 +25.6%, 2025 +3.2%, 2026 +11.9% (to 14 December).

**Why the drawdowns are so deep.** Positions start small, but winners are never trimmed, and coins fall together. Before the crash of May 2021 the account was 0.81 times net long, with 13% of it in ETC and 11% in BNB. The author had predicted a drawdown of 10 to 20% and was wrong.

**Profits come from few trades.** The five best of 875 positions earned 33,062 of the 73,624 USDT price profit in 2023-2026; in 2021-2022 the best five of 471 earned 41,101 of 83,158.

**This is not an out-of-sample test.** The rule, its numbers and a prediction were written down before the first run, each period was run once, and no other setting was tried. But the author had already used these coins and dates for two other strategies and knew how the market had moved.

> The summary in `result.json` shows +71.6% and a drawdown of 25.2% because the P&L of engines before 1.0.1 leaves funding out (issue #64). `endingBalance` includes it. `verify.py` adds funding back where it is missing and prints the strategy's figures above.

### On engine 1.0.1 and later

The figures above come from engine commit `a0e400c`, which fills at the last close. Since 1.0.1 the engine fills a market order sent on a candle close halfway from that close to the candle's high (buy) or low (sell). On daily candles that is a large cost on every trade. Same code, data and settings on 1.0.3:

| | 2021-2022 | 2023-2026 |
|---|---|---|
| **Strategy** | **+16.0%** (115,998.73 USDT) | **+2.1%** (102,076.27 USDT) |
| **Largest daily drawdown** | **56.0%** (2021-05-07 to 2022-11-11) | **37.5%** (2024-12-09 to 2025-11-11) |
| From price / funding / fees, USDT | +48,852 / -32,015 / -839 | +13,169 / -9,526 / -1,566 |
| Worst week | -26.4% | -16.5% |
| Positions, share won | 471, 30% | 875, 32% |

The truth depends on how close to the daily close the orders can really be filled, which daily candles cannot show.

## Limits

- Fills use the last daily close, with no slippage. Orders are sent one minute after that close.
- Each period's 30 coins are the most traded perpetuals of the six months before it, so nothing from the test period picks them. Coins delisted later are included.
- Price steps and fees are frozen in `Fetch.cs`. Real fees depend on the account.
- Tested in backtest only, not in sandbox or live.

## Run it

Engine commit `a0e400c` (0.11.0) for the main figures, 1.0.3 for the second table; .NET SDK 10.0.405. Run from the repository root. The data comes from Binance's public endpoints and needs no key; each fetch takes about three minutes. If one is cut off, run it again. Keep it outside `examples/`, where the test suite would read it.

```sh
DIR=examples/community/owaisahmad870-trend-vote-basket
dotnet build $DIR/TrendVoteBasket.csproj -c Release -o ./plugins
dotnet run --file $DIR/Fetch.cs -- 2023 data/trend-vote-basket
dotnet run --file $DIR/Fetch.cs -- 2021 data/trend-vote-basket-2021
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config $DIR/backtest-2021.json --output ./reports
python $DIR/verify.py reports/trend-vote-basket/result.json
python $DIR/verify.py reports/trend-vote-basket-2021/result.json
```

The last line of each check is a checksum of the result without its three wall-clock fields:

| Period | Data fetched | Checksum on `a0e400c` | Checksum on 1.0.3 |
|---|---|---|---|
| 2023-2026 | 42279 bars, 139793 funding rates | `e09ff731e52bb1da4455c6b0f97580b44666c1497c81335bc2124f8bb9f1a66a` | `f21fe68a7d6b7571f63dd0abcfbf9781e2d34818b23216bff482ba6872383898` |
| 2021-2022 | 24690 bars, 73920 funding rates | `f975d7f12933cfd311afa35fd788000612e0a2c3d52e2665bdf45e9e402a14a0` | `59bb02a412f968a158b57dd4bac79947618057a04311a3d7995fa74479a4b828` |

The committed `result.json`, for 2023-2026 on `a0e400c`, leaves the long lists empty (`equityCurves`, `orders`, `fills`, `positions`, `accounts`, `funding`) and keeps everything else as the engine wrote it. The 2021-2022 run is covered by its checksum. The settings are in the configuration: `voteDays`, `moveDays` and `dailyRisk`.
