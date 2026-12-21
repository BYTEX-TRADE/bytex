# Quiet z-score fade

An original mean-reversion strategy for a quiet market. It is not a parameter
change of the built-in examples: instead of following a breakout or buying a
support bounce, it fades a statistically stretched dip only while the recent
range is narrow, and it stands aside after a losing close.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, long only, no leverage, no shorting)
- Input: 1-minute last-price bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- Engine: BYTEX Engine 1.0.1, commit
  `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`

## Entry

All of the following must hold, with the stretched condition held for
3 consecutive bars:

- Z-score of the close over 50 bars is below -2.
- RSI(14) is at or below 30.
- The 60-bar range width is under 0.8% of the range low (the market is quiet,
  not in free fall).
- The cooldown gate is open: at least 30 bars have passed since the last
  losing position closed.

Entry is a market buy, only while flat, so at most one position is open.

## Exit and risk

- Protective stop under the 60-bar range low, offset by 1 x ATR(14).
- Take-profit target at 1.2R (1.2 times the entry-to-stop distance).
- Time stop after 240 bars if neither stop nor target is reached.
- Sizing is `riskPercent`: 0.05% of the balance is risked on the stop, with a
  hard ceiling of 2% of the balance per position (`maxPercentOfBalance`).

## Data

The reported run uses the repository's deterministic synthetic catalog, so a
reviewer needs no venue account or subscription:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes 20,000 one-minute SIM BTCUSDT bars from a random walk starting at
50,000 USDT on 2025-01-01T00:00:00Z with seed 7
(`TestData.RandomWalkBars`, default seed). Catalog file checksums from the
reported run (SHA-256):

- bars segment:
  `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93`
- bars commit:
  `f070efa52e1b92374a5e7460f60aabff0b62e08a37f4c2cbcdd2f80bc85bc025`
- instrument:
  `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`

Starting balances are 1,000,000 USDT and 10 BTC on the SIM cash venue. The SIM
instrument charges 0.1% maker and taker fees; fills use the engine's simulated
book. There are no parameter overrides: `backtest.json` runs the document
defaults exactly as submitted.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/aidieud-quiet-zscore-fade/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/aidieud-quiet-zscore-fade/backtest.json \
  --output ./reports
```

The engine writes `reports/aidieud-quiet-zscore-fade/result.json`; the
submitted `result.json` is that file from the run reported below.

## Reported result (synthetic data, USDT)

Period 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 bars:

- Orders: 42; positions: 14 (14 closed, 0 open); fills: 31
- Win rate: 57.1% (8 winners, 6 losers)
- Ending USDT balance: 999,656.39 from 1,000,000.00
- Total PnL: -343.61 USDT (-0.03%), all realised
- Fees paid: 560.40 USDT
- Maximum drawdown: 399.53 USDT (0.04%)

Honest read: on this synthetic random walk the strategy is slightly negative
after fees. Gross trading gains do not cover the 0.1% taker fee at this trade
frequency, which is the main lesson of the run; the entry filter keeps
drawdown small (0.04%) but does not create an edge on generated data. No
profitability claim is made.

The backtest was run twice from the same catalog and configuration. Both runs
produced identical figures (orders, positions, fills, ending balance, PnL,
fees, drawdown); only the run timestamps and elapsed time in `result.json`
differ.

## AI disclosure

AI assistance was used to design the document, run the validation and
backtests, and write this README. Every figure above is from real engine runs
on the catalog described here, verified by running the backtest twice.
