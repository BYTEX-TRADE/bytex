# MACD ADX cross

A MACD cross on its own fires constantly in a market that is going nowhere. This strategy takes the cross only when ADX says there is a trend and the directional lines say it points up, and leaves on the opposite cross.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, spot, one-minute last-price bars. Long only.

## Rules

- **Entry, when flat:** the MACD(12, 26, 9) line crosses above its signal, and ADX(14) is above 20, and +DI is above -DI. Market buy.
- **Exit:** the MACD line crosses back below its signal, or the stop 1.5 ATR(14) under the entry is hit. There is no profit target and no trail.

## Position size and risk

- Fixed 0.05 BTC per trade, on a cash account of 10,000 USDT.
- One position at a time.
- Every position has a stop from the bar it opens on.
- The size is kept near 0.05 BTC on purpose. The simulated venue lets an order take only a share of each bar's volume, and at this size every entry and every stop fills whole, so the figures do not depend on how a partly filled stop is treated.

## How it differs from the shipped examples

`ema-cross` is a two-average cross with no filter and no stop. This one uses a different oscillator for entry and exit, adds a trend-strength gate and a direction gate, and always carries an ATR stop.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. From the repository root, with no existing `./catalog`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/2330913310005-source-macd-adx-cross/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/2330913310005-source-macd-adx-cross/backtest.json --output ./reports
```

The data is generated, not downloaded: 5,000 bars, seed 7, start price 50,000 USDT, from 2025-01-01 00:01 to 2025-01-04 11:20 UTC. Fees are the sample instrument's 0.1% maker and taker. No parameter overrides, and the venue's default fill settings. Compare `reports/macd-adx-cross/result.json` with the `result.json` here. Only `runStarted`, `runFinished` and `elapsedSeconds` should differ.

For the second column, delete `./catalog`, run the first command with `20000` in place of `5000`, and run the backtest again.

## Results

| Figure | 5,000 bars (`result.json`) | 20,000 bars |
| --- | ---: | ---: |
| Fills | 78 | 414 |
| Positions | 39, all closed | 207, all closed |
| Winners / losers | 6 / 33 | 33 / 174 |
| Final account value | 9,814.71 USDT | 8,844.19 USDT |
| Net P&L | -185.29 USDT (-1.85%) | -1,155.81 USDT (-11.56%) |
| Fees | 208.56 USDT | 1,458.19 USDT |
| Max drawdown | 186.63 USDT (1.87%) | 1,157.15 USDT (11.57%) |
| Profit factor | 0.22 | 0.19 |
| Average holding time | 9 minutes | 9 minutes |

## What the result means

The strategy loses on this data, mostly to costs: 208.56 USDT of fees against a net loss of 185.29 USDT. The average trade lasts about 9 minutes, and a 0.1% fee on each side is more than a one-minute cross usually moves.

The signal parameters are the first values chosen, not the best of a search.
