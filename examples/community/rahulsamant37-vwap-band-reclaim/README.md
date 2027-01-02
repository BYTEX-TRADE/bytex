# VWAP band reclaim

## Idea

This is a long-only mean-reversion setup on BTC/USD spot data from Bitstamp. It
waits for a completed one-minute close to cross back above the lower band of
the current UTC day's volume-weighted average price (VWAP). It closes when
price crosses back above VWAP. A move below the band alone cannot trigger
an entry. The close must first reclaim it, which filters out some continuing
declines at the cost of a later entry.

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

Use Engine 1.0.1 (upstream commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`),
Python 3 and the .NET 10 SDK. Run from the repository root with a fresh
`./catalog/rahulsamant37-vwap-band-reclaim` directory. The simulator starts
with 10,000 USD and no BTC. No seed or parameter overrides are needed. The
data preparation script downloads a pinned source snapshot, verifies its
SHA-256, selects February 2025, and checks that all 40,320 one-minute bars are
present and contiguous. Its filtered file is kept locally under the ignored
`data/` directory rather than committed to the repository.

```sh
python3 examples/community/rahulsamant37-vwap-band-reclaim/prepare_data.py
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog/rahulsamant37-vwap-band-reclaim --file examples/community/rahulsamant37-vwap-band-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog/rahulsamant37-vwap-band-reclaim --file examples/community/rahulsamant37-vwap-band-reclaim/data/bitstamp-btcusd-1m-2025-02.csv --kind bars --instrument bx-market:v2/SIM/BTCUSD --candle-series bx-candle:v2/SIM/BTCUSD/minute/1/last/provider --timestamp-format unix_s
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rahulsamant37-vwap-band-reclaim/strategy.json --catalog ./catalog/rahulsamant37-vwap-band-reclaim
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/rahulsamant37-vwap-band-reclaim/backtest.json
python3 examples/community/rahulsamant37-vwap-band-reclaim/verify_result.py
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

## Replaying the result

The CLI writes `reports/community-vwap-band-reclaim/result.json`. The final
command compares that file with the [saved run](./result.json), skipping
only the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds`.
To repeat the comparison after the initial import, rerun only the backtest
and verification commands. Two local runs agreed on every other field.

| February 2025 metric | Engine 1.0.1 |
| --- | ---: |
| One-minute bars | 40,320 |
| Orders / fills | 1,589 / 1,592 |
| Closed / open positions | 403 / 0 |
| Winners / losers | 39 / 364 |
| Ending balance | 9,076.90 USD |
| Reported net P&L | −923.07 USD |
| Return | −9.23% |
| Commissions | 770.37 USD |
| Maximum drawdown | 923.07 USD (9.23%) |

Both the ending balance and P&L above come directly from the USD record.
The balance change differs from reported P&L by three cents. Commissions
alone account for about 83% of the reported loss. Even adding those fees
back to the observed P&L leaves a loss of 152.70 USD. A reclaim can occur
very close to VWAP, leaving little room to cover two fees. The fixed size
and exits limit exposure per trade but do little to prevent repeated entries.

The [original 0.11.0 run](https://github.com/rahulsamant37/bytex/tree/0e825816bc017420d7323936c8b2de5d0617aa8f/examples/community/rahulsamant37-vwap-band-reclaim)
recorded 358 closed positions and −663.03 USD P&L on the same bars. The
[1.0.1 release notes](../../../CHANGELOG.md) describe changes to simulated
fills, hold counters and rounding. Use the matching Engine version for
each result. The trading rules and fees have stayed the same.
