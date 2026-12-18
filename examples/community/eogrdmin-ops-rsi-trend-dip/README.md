# RSI trend dip

Long-only mean reversion inside an uptrend, as a version 2 strategy document
(`strategy.json`). No C# required.

## Idea

Short RSI dips in an uptrend tend to snap back; the same dip in a downtrend is
usually just the trend continuing. This strategy separates the two:

- **Market / input:** BTC/USDT, 1-minute bars (`SIM` venue in the submitted
  backtest; retarget the instrument `marketKey` for a live venue).
- **Entry:** RSI(14) below `dipLevel` (38) **and** close above EMA(100)
  (`trendEma`). Market buy, fixed size 0.25 BTC, only when flat.
- **Exit:** RSI(14) above `exitLevel` (62, recovery taken) **or** close below
  EMA(20) (`exitLine`, the dip turned into a trend break). Market close.
- **Sizing / risk:** fixed 0.25 BTC per trade, one position at a time
  (`onlyWhenFlat`), no leverage, no averaging down. The EMA(20) exit is the
  stop; there is no separate bracket.

Parameters (`rsiPeriod`, `dipLevel`, `exitLevel`, `trendEma`, `exitEma`,
`size`) are document parameters and can be swept with `parameterOverrides`.

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: the synthetic sample catalog shipped with the examples (generated, no
redistribution issue), 5,000 one-minute bars, 2025-01-01T00:01Z to
2025-01-04T11:20Z. Starting balances 1,000,000 USDT + 10 BTC, simulated venue
default fees/fills.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/eogrdmin-ops-rsi-trend-dip/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/eogrdmin-ops-rsi-trend-dip/backtest.json --output ./reports
```

## Reported result (`result.json`)

- Orders 22, positions 11 (all closed), win rate 9.1%
- USDT: 1,000,000.00 → 999,681.80, realized PnL −318.20 USDT,
  fees 298.75 USDT, max drawdown 318.95 USDT (0.03%)

Honest read: on this synthetic series the strategy loses, and almost all of
the loss is fees (298.75 of 318.20 USDT). The sample generator's bars have no
real mean-reversion edge to harvest, and 22 taker fills at 0.25 BTC is a lot
of fee drag for 11 short trades. The document is submitted as a runnable,
checkable example of combining an RSI condition with a trend filter and a
two-condition exit — not as a profitable system. On real data the first
things to test are a lower `dipLevel` (fewer, deeper dips), maker/limit entry,
and a larger timeframe.
