# VWAP band reclaim

## Idea

This is a long-only mean-reversion setup on BTC/USD spot data from Bitstamp. It
waits for a completed one-minute close to cross back above the lower band of
the current UTC day's volume-weighted average price (VWAP). It closes when
price crosses back above VWAP. This is not the support-level bounce or
moving-average cross in the shipped examples: the entry and exit are defined
relative to an intraday, volume-weighted reference and its rolling deviation
band.

## Market, timeframe, and risk

- Market data: Bitstamp BTC/USD spot
- Execution: simulated cash market `SIM/BTCUSD`
- Timeframe: one-minute bars
- Entry: price crosses up through the 1.5-standard-deviation lower VWAP band
- Exit: price crosses up through VWAP
- Position sizing: fixed 0.01 BTC per entry; only one position may be open
- Protective risk: 0.75% stop from entry, 1.5R target, and a 12-bar time stop
- Simulation assumptions: fixed 0.1% maker/taker fees, OHLC-path bar execution,
  a 10% bar-volume participation cap, and no spread model

The VWAP resets at 00:00 UTC. The band deviation lookback is 50 bars.

## Reproduce

Run from the repository root. Python 3 and the .NET 10 SDK are required. The
data preparation script downloads a pinned source snapshot, verifies its
SHA-256, selects February 2025, and checks that all 40,320 one-minute bars are
present and contiguous. Its filtered file is kept locally under the ignored
`data/` directory rather than committed to the repository.

```sh
python3 examples/community/rahulsamant37-vwap-band-reclaim/prepare_data.py
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/rahulsamant37-vwap-band-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file examples/community/rahulsamant37-vwap-band-reclaim/data/bitstamp-btcusd-1m-2025-02.csv --kind bars --instrument bx-market:v2/SIM/BTCUSD --candle-series bx-candle:v2/SIM/BTCUSD/minute/1/last/provider --timestamp-format unix_s
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rahulsamant37-vwap-band-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/rahulsamant37-vwap-band-reclaim/backtest.json
```

The source is
[Bitstamp BTC/USD minute data](https://github.com/ff137/bitstamp-btcusd-minute-data),
pinned to commit `95c8e969f43879ab555fb9cea70f0be252b19f88`. The source snapshot
SHA-256 is
`d3a20645ae9d23a6fe41ad4864ce7a4088f1c713affa12b4c4bb8958b88900c9`.
February 2025 is after the source's Kaggle-derived historical segment; these
API-collected update rows are licensed CC BY 4.0. Required attribution:
"Bitstamp BTC/USD minute data, github.com/ff137/bitstamp-btcusd-minute-data".
The prepared file filters the source to 2025-02-01 00:00 UTC inclusive through
2025-03-01 00:00 UTC exclusive and does not alter its OHLCV values. See the
source's [data licensing terms](https://github.com/ff137/bitstamp-btcusd-minute-data/blob/95c8e969f43879ab555fb9cea70f0be252b19f88/DATA_LICENSE)
and [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
The prepared CSV SHA-256 is
`c569c9372f217e29a7cca9b32f7adc0f5db35ad1b12f3bbdf5a8a110a24e45b2`.
The included `result.json` and the reported metrics are derived from that
dataset and are made available under CC BY 4.0 with the attribution above.

The simulation uses the included `instrument.json`, with a fixed 0.1% fee on
each side. This is a simplified fee assumption, not Bitstamp's historical fee
tier or a spread/slippage estimate. The backtest is a historical simulation,
not evidence of future performance.

The checked-in [`result.json`](./result.json) is the result emitted by this
configuration with Bytex Engine 0.11.0 at source commit
`ed4badf8f83fa5b3b210ce28157db6440fcd5759`. On the fixed interval, it
processed 40,320 bars and recorded
1,553 orders and 358 closed positions. The account ended at 9,337.02 USD, for
a loss of 663.03 USD (-6.63%); commissions were 678.99 USD and maximum
drawdown was 664.81 USD (6.65%). There were 35 winning and 323 losing
positions. This strategy lost money on the tested interval; the result is
reported as measured, not presented as a profitable or production-ready
strategy. Re-running the commands writes a fresh result under
`reports/community-vwap-band-reclaim/`.
