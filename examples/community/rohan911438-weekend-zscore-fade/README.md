# Weekend z-score fade

A mean-reversion strategy that trades only on Saturdays and Sundays (UTC) in BTCUSDT spot.

## Idea

Weekend order books are thinner, so a sharp move away from the recent average is more likely to be a liquidity
effect than new information. The strategy buys a weekend dip and gives it back at the average. It never holds a
position into the working week.

## Rules

| Item | Value |
| --- | --- |
| Market | `bx-market:v2/BINANCE/BTCUSDT` (spot) |
| Bars | 1-hour, last-price, `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` |
| Signal | z-score of the close over the last `lookback` bars (default 48) |
| Entry | A bar closes inside Saturday or Sunday UTC (`cond.time.window`, `sat,sun`) and the z-score is below `entryZ` (default -2). Market buy, only when flat. |
| Exit | The z-score is back at or above 0, or the first bar of Monday UTC arrives, whichever is first. Market close. |
| Sizing | Fixed, 0.5 BTC per entry (parameter `size`). |
| Risk | One position at most, never held past the weekend. There is no stop loss, so one weekend can lose the whole move against the entry. |

The parameters are the defaults; none were tuned on the data below.

## Data

Binance public spot klines, BTCUSDT, 1-hour, every month of 2024 (2024-01-01 00:00 to 2024-12-31 23:00 UTC, 8,784 bars).
Source: `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`. `fetch-data.sh` downloads the twelve
archives and checks each against the SHA-256 Binance publishes next to it. The joined file has SHA-256
`9930b0ce81dc870211d33d50d81bda03313fac90a46895672f99847d0b6c7587`.

## Reproduce

Engine commit `a0e400c` (upstream `main`), .NET SDK 10.0.405, from the repository root.

```sh
S=examples/community/rohan911438-weekend-zscore-fade
bash $S/fetch-data.sh
dotnet run --project src/Bytex.Cli -- documents validate --document $S/strategy.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path $S/catalog --file $S/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path $S/catalog --file $S/klines-1h-2024.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
dotnet run --project src/Bytex.Cli -- documents validate --document $S/strategy.json --catalog $S/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $S/backtest.json --output ./reports
```

`instrument.json` gives the spot pair 2-decimal prices and 5-decimal sizes, and the 0.1 % maker and taker fee
Binance charges on spot. The backtest uses the Engine's simulated venue with those fees and its default fill model.
There is no random seed: running it twice gives the same fills and balances (only the wall-clock fields
`runStarted`, `runFinished` and `elapsedSeconds` differ).

## Result (committed in `result.json`)

All amounts are USDT.

| Figure | Value |
| --- | --- |
| Orders / positions | 54 / 27 (all closed) |
| Winners / losers | 13 / 14 (win rate 48.1 %) |
| Starting / ending balance | 100,000.00 / 96,300.73 |
| Total P&L | -3,699.27 (-3.70 %) |
| Fees paid | 1,754.55 |
| Maximum drawdown | 6,128.03 (6.01 %) |
| Profit factor | 0.49 |

**The strategy lost money over 2024.** About half the loss is fees (1,754.55) and the rest is the trades themselves.
This entry is a reproducible test of the weekend-liquidity idea with the numbers published as they came out; it
makes no claim of profit. A reviewer can change `lookback`, `entryZ` and `size` through `parameterOverrides` in
`backtest.json` to explore, but a result chosen that way on the same year would be in-sample.
