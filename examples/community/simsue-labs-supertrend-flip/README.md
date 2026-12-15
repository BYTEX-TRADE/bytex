# Supertrend flip, both ways, with a cooldown

**Idea.** The Supertrend line is an ATR band that follows price and only tightens until a close goes through it. So the band is both the entry and the exit: buy when the close crosses above the line, sell when it closes back below. There is no target and no trail — the band already carries the trend and the volatility — and the only brake on how often it can flip is a cooldown after every close. This is the strategy in my set that comes closest to a pure "follow the line" rule, with no second filter at all.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous, 5,000 bars, cash account, 10,000 USDT, 0.05 BTC per trade.

**Rules (committed version).**

| step | rule |
| --- | --- |
| entry | close **crosses above** the Supertrend line (`ind.supertrend` ATR period **10**, multiplier **3.0**) |
| exit | close **crosses below** the same line (`act.close`), no target, no trail |
| cooldown | **60** bars after any position closes |
| order | market **buy**, fixed 0.05 BTC, only when flat |

**Three runs.** Outputs of the `bytex-strategy-run` workflow on this fork; `strategy.json` and `backtest.json` reproduce the committed one.

| variant | round trips | win rate | fees (USDT) | net PnL (USDT) | max DD | Sharpe | profit factor | expectancy | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **10 / 3.0, 60-bar cooldown (committed)** | **19** | **36.8 %** | **100.05** | **+13.24** | **0.91 %** | **0.73** | **1.09** | **0.70** | [49643947108](https://github.com/simsue-labs/ext-f-audit/actions/runs/49643947108) |
| 20 / 2.0, 60-bar cooldown | 31 | 35.5 % | 164.56 | -51.80 | 0.76 % | -4.24 | 0.74 | -1.67 | [49642677752](https://github.com/simsue-labs/ext-f-audit/actions/runs/49642677752) |
| 10 / 3.0, 240-bar cooldown | 12 | 33.3 % | 63.85 | -0.78 | 0.53 % | -0.05 | 0.99 | -0.07 | [49643118709](https://github.com/simsue-labs/ext-f-audit/actions/runs/49643118709) |

**What the sweep says.**

1. **The band is crossed far more often than the fee bill can afford.** The committed settings trade 19 round trips in 5,000 bars and pay 100.05 USDT to make 113.29 gross: the fees are 88 % of the gross, and the +13.24 that is left is what remains after that subtraction rather than a margin.
2. **A tighter band is worse, and in the direction the fee arithmetic predicts.** Period 20 / multiplier 2.0 flips 31 times, pays 164.56 and ends -51.80. Doubling the number of round trips roughly doubles the fee bill and the net follows it, exactly as in my other community strategies.
3. **The cooldown can cut the fees but not the outcome.** At 240 bars the fees fall to 63.85 and the round trips to 12, and the strategy ends -0.78: the trades the cooldown removed were the ones paying for the rest. That is the honest reading of this document — on one-minute synthetic bars a pure line-cross has no edge that survives its own commission, and the useful output is the measurement, not the strategy.

**Reading the committed run.** 38 orders, 19 closed positions, 7 winners and 12 losers, average holding time 1 h 29 m, +13.24 USDT (+0.13 %) after 100.05 USDT of fees, max drawdown 0.91 %, Sharpe 0.73, profit factor 1.09, expectancy 0.70 USDT per trade. A drawdown of 0.91 % against a profit of 0.13 % is the number that matters: the equity spent more time below its start than above it.

**Honest limitations.**

- The sample catalog is the repo's deterministic random walk (seed 7) with a slight upward drift, and this document is long-only, so part of the result is the drift.
- `ind.supertrend` on one-minute bars re-draws its band constantly; the flip count is a property of the timeframe as much as of the parameters, and a 15-minute or hourly series would flip far less and pay far less in fees.
- Cash account, one venue, fixed size, no funding and no slippage model beyond the venue's `ohlcPath` fill.
- Nineteen round trips is a small sample; nothing here should be read as an edge either way.

**Reproduce.**

```
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/simsue-labs-supertrend-flip/strategy.json
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/simsue-labs-supertrend-flip/backtest.json --output ./reports
```
