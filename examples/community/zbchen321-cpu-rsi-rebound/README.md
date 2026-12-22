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

All five positions closed on the time limit in this fixture. The run exercised placement and cancellation of the resting protective orders. Separate price paths would be needed to exercise stop and target fills. The synthetic series illustrates engine behavior and provides no evidence of expected market performance.

AI disclosure: OpenAI Codex assisted with strategy design, JSON configuration, execution, and documentation. The figures are from actual BYTEX CLI runs and the included `result.json`.

The participant independently replayed this configuration on Windows 11. The included result is from that replay.
