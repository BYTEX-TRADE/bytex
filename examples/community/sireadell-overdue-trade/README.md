# Overdue trade

**Result: the entry FAILS. The theory about movement held on generated prices, but on real prices the clock made the
strategy worse than having no clock, and worse than an ordinary time stop, on both coins.** Rules and pass marks were
published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-overdue-trade)
before any market data was read for this rule.

How long should a trade that goes nowhere be left open? In hours there is no good answer, because a quiet week and a
wild day are not the same thing. In price movement there is one, and it does not have to be fitted.

A price with no trend, bought with a stop some distance below and a target some distance above, uses up on average

```text
stop distance x target distance
```

of squared price change before it touches either. This strategy gives each trade that much movement and no more. A
trade that has used it all, and has reached neither its stop nor its target, is overdue. It is sold at the next open,
whatever its profit. The entry is measured with the same ruler: the strategy buys a fresh high over the last budget of
movement, not over a number of candles.

`BTCUSDT` spot, 1 hour candles, long only, cash account, no leverage. `ETHUSDT` is the second market.

**What it does not claim.** Closing a trendless trade does not by itself make money. In a market with no trend, what an
overdue trade can still expect before fees is zero, so closing it neither wins nor loses. What it can bring is less time
in the market and room for the next trade. The measure that matters is therefore what overdue trades do when they are
left alone, and that is pass mark 1.

## Rules

Decisions are made once, at the close of a candle, from closed candles only. Market orders are for the next open.

| Part | Rule |
| --- | --- |
| Movement | running total of (close minus previous close) squared, in USDT squared |
| Budget | (8 % of the price) x (16 % of the price) |
| Look-back | go back from the last close until the squared changes add up to the budget at that close. At most 5,000 candles; if the budget is not reached, no trade |
| Entry | the last close is above every earlier close of the look-back, and the close before it was not already a high of it. Buy at the next open |
| Size | 2 % of equity at risk at the stop, and never more than 25 % of equity. With an 8 % stop both give 25 % |
| Stop | resting from the fill on, 8 % below the entry price |
| Target | resting from the fill on, 16 % above the entry price |
| Overdue | the squared changes since the fill, the first measured from the entry price, have reached the budget. Sell at the next open |

There is one position at most. Nothing is added to it, and after an exit a new entry needs a new signal.

### Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `stopFraction` | 0.08 | entry to stop |
| `targetFraction` | 0.16 | entry to target |
| `overdueFactor` | 1 | how many budgets a trade may use |
| `riskFraction` | 0.02 | equity lost if the stop fills at its own price |
| `maxExposure` | 0.25 | cap on the position as a share of equity |
| `exitClock` | `movement` | `movement`; `none` and `bars` are the two controls |
| `maxBars` | 240 | the time stop of the `bars` control, in candles |

The 8 %, the 16 % and the 1 to 2 ratio are ours, chosen as round numbers. The time limit is not a setting: it follows
from them.

## Risk

- The stop is at the venue from the moment of the fill, so it also covers the rest of the candle the trade was opened in.
- It stays there while an overdue trade is being sold. The venue may fill only part of a sale at one open; the rest is
  offered again at each next open and is protected all the while.
- Both exits are reduce-only, so neither can open a short position.
- A gap below the stop fills at the gap. The 2 % is a plan, not a promise.
- If an entry fills in part, the exits are sized to the part that was bought and the remainder is dropped.
- When a stop and an overdue signal fall in the same candle, the stop has already closed the trade.

## Why the budget is what it is

Take a price that is as likely to gain as to lose on every step. Its changes do not add up to anything on average, and
neither do the products of two different changes. So the average of the *sum of the squared changes* up to the exit is the
same as the average of the *squared distance* from entry to exit. If a trade can only leave at the stop (A below) or the
target (B above), a price with no trend leaves at the stop B/(A+B) of the time, and the squared distance averages

```text
A^2 x B/(A+B) + B^2 x A/(A+B) = A x B
```

Nothing in this asks how volatile the market is, or whether volatility changes on the way. `tests/BudgetTests.cs` checks
it by exact recursion on small walks, including one whose step size changes.

What holds exactly, and what does not, with hourly candles:

- **Looking once an hour costs nothing.** The identity holds however rarely the price is looked at, as long as the last
  leg, from the last close to the exit price, is counted. The strategy cannot count that leg, because the trade is over
  by then. `check` does count it.
- **Jumping past the stop or target adds movement.** When a trade can leave only at a close, or across a gap, the exit
  is beyond the barrier and the average is above A x B. For the generated candles of mark 4 we expect about 6 % from
  this alone, worked out before the run.
- **The budget is an average, not a limit.** With a target twice as far as the stop, about 37 % of the trades of a
  market with no trend use more than one budget. So an overdue trade has not been *proved* trendless.
- **A gentle trend does not show in the movement used.** With a target at twice the stop, a slight upward trend leaves
  the average almost where it was, and only a strong one shortens it. What a trend changes first is the share of trades
  that reach the target, which is one third without one.
- It is about a price with no trend in the price itself, not in its logarithm, and before fees.

## Pass marks

Written down before any market data was looked at for this rule, and not changed since.

Controls: **A** (`exitClock: none`) is the same entry with stop and target only. **B** (`bars`) has an ordinary time stop
of 240 candles. **C** holds the coin all the time at the same average exposure; it pays no fees here, which favours it.

| Mark | Passes when | Result |
| --- | --- | --- |
| 1. The key test | in control A, from the moment a trade became overdue to its real exit, after fees, in units of the planned risk: the mean over BTC and ETH together is at most +0.05, with at least 40 overdue trades. Fewer than 40 is "not enough evidence" | **not met**: +0.052 over 125 overdue trades |
| 2. Against no clock | return divided by maximum drawdown is above control A on both coins | **not met**: BTC 0.314 against 0.482, ETH 0.267 against 0.284 |
| 3. Against a time stop | the same figure is above control B on at least one coin, and maximum drawdown is not larger on either | **not met**: BTC 0.314 against 0.864, ETH 0.267 against 0.517 |
| 4. The theory | on generated closes with no trend, the mean movement used by trades in control A is within 10 % of the budget | met: 1.081 budgets |

The mark we thought most likely to fail is 2. A few long winners often pay for a breakout rule, and some of them will be
called overdue on the way.

For mark 1, the sale that did not happen is priced at the next open, and the fee comes off the difference. The entry fee
is the same in both cases. Trades still open at the end of the data are left out and counted.

## Results

Binance hourly candles, January 2018 to November 2026, 100,000 USDT to start, 0.1 % fee per fill.

| | BTC movement | BTC none | BTC bars | ETH movement | ETH none | ETH bars |
| --- | --- | --- | --- | --- | --- | --- |
| Return | 8.91 % | 13.83 % | 19.56 % | 10.25 % | 11.19 % | 17.84 % |
| Maximum drawdown | 28.42 % | 28.68 % | 22.63 % | 38.38 % | 39.42 % | 34.51 % |
| Return / drawdown | 0.314 | 0.482 | 0.864 | 0.267 | 0.284 | 0.517 |
| Closed trades: stop, target, clock | 166: 80, 34, 52 | 143: 91, 52, 0 | 182: 77, 36, 69 | 256: 126, 50, 80 | 236: 152, 84, 0 | 257: 135, 69, 53 |
| Average exposure | 10.8 % | 14.8 % | 9.1 % | 9.7 % | 12.2 % | 9.7 % |
| Fees, USDT | 8,676 | 7,727 | 10,164 | 15,869 | 13,891 | 15,175 |
| Control C, return / drawdown | 3.188 | 3.359 | 3.121 | 2.162 | 2.263 | 2.163 |

After the overdue moment (mark 1): 125 overdue trades, mean +0.052 planned risks, 95 % interval -0.171 to +0.276.

| Year, BTC | Return % | Max drawdown % | Trades closed | Fees USDT |
| --- | ---: | ---: | ---: | ---: |
| 2018 | -4.96 | 15.75 | 30 | 1399.73 |
| 2019 | 6.83 | 13.97 | 19 | 1034.66 |
| 2020 | 15.76 | 8.15 | 27 | 1447.66 |
| 2021 | -8.31 | 18.46 | 35 | 1958.55 |
| 2022 | -17.25 | 21.79 | 14 | 728.59 |
| 2023 | 18.42 | 4.70 | 12 | 576.27 |
| 2024 | 0.21 | 11.59 | 18 | 937.80 |
| 2025 | 0.67 | 6.12 | 6 | 326.93 |
| 2026 | 2.24 | 5.21 | 5 | 265.47 |

Robustness, not used to choose anything:

| | BTC return % | BTC max drawdown % | ETH return % | ETH max drawdown % |
| --- | ---: | ---: | ---: | ---: |
| Overdue factor 0.5 | -1.18 | 27.13 | -4.79 | 36.82 |
| Overdue factor 1.5 | 3.93 | 31.25 | 6.31 | 40.95 |
| Overdue factor 2 | 2.88 | 27.96 | -2.7 | 40.67 |
| Stop 6 %, target 12 % | 23.27 | 22.78 | -7.19 | 29.96 |
| Stop 10 %, target 20 % | 0.87 | 25.49 | 51 | 19.12 |

The full output is in `evidence/results/`.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin
dotnet build examples/community/sireadell-overdue-trade/strategy -c Release -o ./data/overdue-trade/plugins/overdue-trade

# the tests: rules, budget, backtests. They need no data
dotnet test examples/community/sireadell-overdue-trade/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- binance --symbol BTCUSDT --out ./data/overdue-trade/binance --catalog ./data/overdue-trade/catalog
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- binance --symbol ETHUSDT --out ./data/overdue-trade/binance --catalog ./data/overdue-trade/catalog

# the submitted run, and a replay of it from its fills alone
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- check --result reports/sireadell-overdue-trade/result.json --catalog ./data/overdue-trade/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
```

The controls and the robustness runs. Run `-000` of each controls batch is the submitted rule, `-001` is control A and
`-002` is control B. `check` reads any of them; for a run with other distances, give it `--stop` and `--target`.

```sh
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/evidence/controls-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/evidence/controls-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/evidence/robustness-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/evidence/robustness-eth.json
```

The pass marks. Each command prints PASS or FAIL:

```sh
# mark 1
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- overdue --catalog ./data/overdue-trade/catalog --results "data/overdue-trade/reports/overdue-controls-btc-001/result.json|bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider,data/overdue-trade/reports/overdue-controls-eth-001/result.json|bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"

# marks 2 and 3
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- marks --catalog ./data/overdue-trade/catalog --btc-movement data/overdue-trade/reports/overdue-controls-btc-000/result.json --btc-none data/overdue-trade/reports/overdue-controls-btc-001/result.json --btc-bars data/overdue-trade/reports/overdue-controls-btc-002/result.json --eth-movement data/overdue-trade/reports/overdue-controls-eth-000/result.json --eth-none data/overdue-trade/reports/overdue-controls-eth-001/result.json --eth-bars data/overdue-trade/reports/overdue-controls-eth-002/result.json

# mark 4: generated closes, no data needed
dotnet run --project examples/community/sireadell-overdue-trade/tool -c Release -- theory
```

Without a network connection, `evidence/offline.json` runs the rule and both controls on the Engine's own sample
candles. Those move far less than hourly BTC, so the distances and the risk there are a tenth of the real ones. It shows
that the package works and says nothing about markets.

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/overdue-trade/plugins backtest --config examples/community/sireadell-overdue-trade/evidence/offline.json
```

## How mark 4 is run

The Engine's sample generator has a small upward drift built in, 0.004 % a candle. The tool divides it out and is left
with closes that have no trend. It then uses the strategy's own entry and clock on them, with a stop of 0.8 % and a
target of 1.6 %, because the generator's candles are about a tenth the size of real hourly ones. Only closes are used:
the generator draws its highs and lows apart from its closes, so they are not part of the same walk. New trades stop
3,000 candles before the end of each path, so slow trades are not cut off and lost. It prints the count of any that were.

## Limits

- Our drawdown floor entry already used hourly BTCUSDT candles from 2018. BTC is not an unseen market to us, though this
  rule was never run on it.
- BTC and ETH often move together, so trades that overlap in time are not independent. The real interval of mark 1 is
  wider than the one printed.
- Slow, steady rises use little movement and are left alone. Rough ones that would have ended well are cut.
- One very large candle can use most of a budget in an hour.
- Exposure is never above 25 %, so returns will be small next to holding the coin.
- The backtest charges 0.1 % per fill and no spread. An order gets at most a tenth of a candle's volume.
- Position and equity are read in USDT. The strategy expects an account that starts with no coin.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #3909 recovery relay | adds up daily shortfall below a peak and exits at a limit | counts movement in both directions from the entry; the limit is not chosen, it follows from the stop and the target |
| #3804 volume imbalance sampling | builds candles by signed volume | keeps hourly candles and measures a trade's life in squared price change |
| #3145 variance-ratio regime breakout | uses a variance ratio to choose when to trade | no regime filter; movement sets the look-back and the exit |
| #2600, #1329, #3744 and others | time stop in candles | that is control B here |
| #76, #2214 and others | breakout over a number of candles | the look-back is set by movement |

## Files

| Path | What it is |
| --- | --- |
| `strategy/MovementRule.cs`, `TradeClock.cs` | the budget, the look-back, the entry and the clock, as plain arithmetic in `decimal` |
| `strategy/OverdueTradeStrategy.cs` | the orders |
| `tests/` | hand-worked closes, the exact walks, backtests through the Engine, the measuring code |
| `tool/` | the importer, the replay and the pass marks |
| `backtest.json` | the submitted run |
| `evidence/` | the configurations of the controls, the robustness runs and the offline run |
| `CHANGES.md` | where the build differs from the first design, and why |
