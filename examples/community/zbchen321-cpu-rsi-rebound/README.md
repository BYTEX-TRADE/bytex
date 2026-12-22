# Oversold RSI rebound

This long-only example looks for an up candle during an oversold interval. It uses RSI(14) and completed one-minute candles for BTCUSDT spot on the simulated SIM venue. After RSI warms up, it enters when RSI is below 30 and the candle closes above its open.

Each entry buys 0.02 BTC at market. The strategy starts flat, permits one position at a time, and runs in a cash account with no leverage. It places a stop 0.5% below the entry and a target 1% above it. The first exit to execute closes the trade, with a 30-bar time exit if neither price level is reached. The stop level is a trigger and execution depends on the simulator.

## Reproduce

Use .NET SDK 10.0.100 and BYTEX commit `9a6856b11a0cf7aad80eb03e0866953200437563`. With this directory under `examples/community/zbchen321-cpu-rsi-rebound`, run these commands from the repository root. Use a fresh catalog directory for the generator.

```sh
dotnet build
dotnet run --no-build --project examples/Bytex.Examples -- write-sample-catalog ./catalog-rsi-rebound 5000
dotnet run --no-build --project src/Bytex.Cli -- documents validate --document examples/community/zbchen321-cpu-rsi-rebound/strategy.json --catalog ./catalog-rsi-rebound
dotnet run --no-build --project src/Bytex.Cli -- backtest --config examples/community/zbchen321-cpu-rsi-rebound/backtest.json --output ./reports-rsi
```

The repository's sample generator produces 5,000 synthetic random-walk candles at seed 7 and an initial price of 50,000 USDT. The first timestamp is 2025-01-01 00:01 UTC and the last is 2025-01-04 11:20 UTC. The account starts with 10,000 USDT and no BTC. The default simulation uses the OHLC path, zero configured latency and random slippage probability, fill-model seed 42, and instrument fees of 0.1% for makers and takers. There are no strategy parameter overrides.

## Observed result

The CLI validator returned zero warnings with the generated catalog. Two independent backtest invocations produced matching result fields apart from wall-clock metadata (`runStarted`, `runFinished`, and `elapsedSeconds`).

| Metric | Value |
| --- | ---: |
| Submitted orders, including protective orders | 20 |
| Fills | 10 |
| Closed positions | 5 |
| Open positions at end | 0 |
| Final account value | 9,999.41687 USDT |
| Net P&L | −0.58313 USDT |
| Fees | 10.19913 USDT |
| Maximum drawdown | 11.9010906 USDT |

All five positions closed on the time limit in this fixture. The controlled cases below isolate the other exit routes.

## Verify execution and replay archived candles

After `dotnet build`, run the verification script from the repository root with Python 3.10 or later. It uses the standard library and creates a fresh directory for each run.

```sh
python examples/community/zbchen321-cpu-rsi-rebound/verify.py
python examples/community/zbchen321-cpu-rsi-rebound/verify.py --historical
```

The first command works offline. It builds four short, deterministic inputs and checks the orders and fills emitted by BYTEX for the same strategy document. The script fails if the exit uses the wrong order type, the unused protective order remains working, the position remains open, or exposure leaves the 0–0.02 BTC range.

| Case | Expected engine behavior | Observed |
| --- | --- | --- |
| Stop | Sell with a stop-market order and cancel the target | Sold 0.02 BTC at 48,775.40 USDT one bar after entry |
| Target | Sell with a limit order and cancel the stop | Sold 0.02 BTC at 49,510.70 USDT one bar after entry |
| Time limit | Sell at market after 30 bars and cancel both resting orders | Sold 0.02 BTC at 49,019.50 USDT exactly 30 bars after entry |
| No signal | Stay flat during the rising and flat fixture | Zero orders |

The second command also downloads Binance's January and July 2025 BTCUSDT one-minute spot archives. The script pins and verifies each ZIP's SHA-256, checks minute spacing, and labels each candle at its close boundary. No API key or data subscription is needed. It replays the months separately from 10,000 USDT on SIM using the same strategy and fee model. Each month begins with fresh indicator state and has 44,640 bars. Raw venue data is fetched directly from [Binance Public Data](https://github.com/binance/binance-public-data).

| Month (UTC candle-open dates) | Sell fills by type (stop / limit / market) | Net P&L (USDT) | Fees (USDT) | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: |
| January 2025 | 31 / 5 / 131 | −648.61925740 | 664.99465740 | 663.03767420 |
| July 2025 | 11 / 1 / 201 | −766.06744243 | 965.00643058 | 766.06744243 |

Adding commissions back to the recorded P&L gives 16.37540000 USDT in January and 198.93898815 USDT in July on the realized fill paths. Both are smaller than the corresponding fees. This is an accounting comparison. A lower-fee simulation could produce different executions. These two fixed periods are examples of how execution costs affect this entry rule. Minute OHLC does not identify intrabar order or actual order-book liquidity. The results use BYTEX's simulated OHLC path.

The script prints the path to `verification.json`. This summary records the deterministic metrics. The full engine-generated reports for each case are in its neighboring case directories.

AI disclosure: OpenAI Codex assisted with the strategy, configuration, verification script, and documentation. The participant personally replayed the submitted strategy on Windows and produced the baseline `result.json`. Codex executed the supplemental controlled cases and historical replays. Their output is in `verification.json`.
