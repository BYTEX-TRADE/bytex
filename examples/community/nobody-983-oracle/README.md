# ORACLE

ORACLE is a deterministic, long-only example strategy for BTC/USDT spot. It
uses one-minute bars to identify confirmed uptrend and range regimes, then
combines EMA, RSI, and Bollinger Band evidence to decide whether to enter.
This is a synthetic backtest demonstration, not investment advice, a validated
trading system, or a recommendation for live execution.

## Strategy source and project

The strategy implementation is kept in the canonical example source at
[`examples/Bytex.Examples/Oracle/`](../../Bytex.Examples/Oracle/). This project
links those source files instead of maintaining a second copy. The small
`OracleCommunityPlugin` type makes the assembly loadable by the CLI; the
strategy itself is resolved by its type name through BYTEX's built-in
`bytex.importable` provider.

## Decision flow

- EMA, ADX, ATR, RSI, and Bollinger Band indicators are updated from completed
  bars. The strategy withholds decisions for invalid, incomplete, future-dated,
  or stale input.
- Regime classification has confirmation hysteresis. Only a confirmed
  uptrend or range can produce a long entry; other regimes are declined.
- Weighted trend, momentum, and range-position evidence must pass confidence,
  agreement, and risk/reward thresholds.
- A long entry is submitted as a market bracket with a stop-market loss leg and
  limit target leg. Adverse evidence requests cancellation and a reduce-only
  close. A protective-order failure latches entries off and requests a
  reduce-only recovery exit.
- On the market, ORACLE manages only its own position. Another strategy's
  position blocks a new entry. The configured simultaneous-position count is
  an upper bound; the implementation also requires no open market position
  before entry, so it does not pyramid.

## Risk and execution assumptions

The sample uses a cash SIM venue, starting with 1,000,000 USDT and 10 BTC. The
instrument's maker and taker fees are each 0.1%. `backtest.json` selects the
Engine's `ohlcPath` bar execution mode. The simulated venue's fill, fee, and
bar-path behavior is not a forecast of exchange execution.

Risk sizing uses free quote balance and rounded stop distance, and caps risk
with a 0.5% per-trade budget, 0.02 BTC maximum position, 1,000 USDT maximum
exposure, and available cash. It rejects inverse instruments, missing currency
codes, and instruments whose settlement currency differs from quote currency;
it performs no FX conversion. The example's BTC/USDT spot setup settles in
quote currency. These strategy-level controls do not replace host-level
account loss, drawdown, or order-policy limits.

Sizing is anchored to the signal bar close and does not include commissions,
spread, slippage, gaps, or entry-price differences. Protective recovery and
shutdown are asynchronous requests, not guarantees; live venue races,
cancellation acknowledgements, partial fills, and venue-specific bracket
semantics have not been validated.

## Reproduce the run

Run these commands from the repository root with the .NET 10 SDK. The catalog
generator writes the SIM BTC/USDT instrument and 5,000 synthetic one-minute
bars using seed 7, a 50,000 USDT initial price, and a 2025-01-01 00:00 UTC
initial timestamp (the first one-minute bar is stamped 00:01 UTC). The
generator's deterministic random-walk implementation is
[`TestData.RandomWalkBars`](../../Bytex.Examples/TestData.cs).

```bash
dotnet publish examples/community/nobody-983-oracle/OracleCommunity.csproj \
  -c Release -o ./plugins/nobody-983-oracle
dotnet run --project examples/Bytex.Examples -c Release -- \
  write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- \
  --log-level Warning --plugins ./plugins backtest \
  --config examples/community/nobody-983-oracle/backtest.json
cp reports/nobody-983-oracle/oracle-nobody983-5000/result.json \
  examples/community/nobody-983-oracle/result.json
```

`backtest.json` records the strategy parameters, risk settings, venue, starting
balances, input series, bar execution mode, and report directory. Its catalog
path is relative to the repository root. The Engine-generated
[`result.json`](./result.json) is the report from that configuration; timing
and engine-generated run metadata may vary when it is reproduced.

## Recorded synthetic result

For the committed strategy and the run above, the Engine report records 62
closed positions and 53.2% winners. ORACLE's realized P&L was **-82.19894366
USDT after 124.00388647 USDT in commissions**. The estimated pre-commission
price P&L was **+41.80494281 USDT**; this does not remove or offset the
fee-inclusive loss. The report's maximum drawdown was 83.50861685 USDT.

These are results from one seeded synthetic path, not historical validation,
an out-of-sample result, or evidence of profitability. Run IDs and benchmark
timings vary in the in-memory benchmark. This Engine configuration pins its
`runId`; runtime metadata and elapsed time can still vary. Strategy performance
metrics are expected to reproduce with the same Engine, data generator, seed,
configuration, and execution model.

## Known limitations

- Only long entries in confirmed uptrends and ranges are implemented. The
  confidence values are heuristic and uncalibrated.
- Risk sizing supports only valid, non-inverse instruments settling in their
  quote currency. No FX conversion is attempted.
- Intrabar OHLC matching is simulated; the tick sequence inside a real candle
  is unknown.
- Risk estimates exclude fees, gaps, spread, slippage, market impact, and live
  margin behavior.
- Recovery and shutdown orders do not guarantee a flat position or continuous
  protection on a live venue. This example is not live-trading-ready.
