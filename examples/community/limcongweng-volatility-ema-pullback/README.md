# Volatility-gated EMA pullback

Long/flat trend-pullback strategy document (Engine v2 JSON), contributed for
the Bytex hackathon Community strategy track. Prepared with AI assistance;
every figure below is from actually running the engine (see `result.json`).

## Idea
Most EMA-cross entries buy the cross itself and get chopped in noise. This
strategy waits for a pullback inside an established uptrend and buys the
reclaim, only when momentum is real:

- Market/timeframe: BTCUSDT, 1-minute bars (SIM catalog, synthetic sample data).
- Trend filter: fast EMA(30) above slow EMA(120).
- Volatility/momentum gate: EMA separation at least 0.15% of the slow EMA
  (`ind.distance` percent), so flat, directionless markets are skipped.
- Entry: price crosses back above the fast EMA (pullback reclaim) while both
  gates hold. Fixed size 0.25 BTC, only when flat.
- Exit: price crosses below the slow EMA, or the protective `risk.exit`
  bracket: stop 2.5×ATR(14) from entry, target 2R.

This differs from the shipped examples: `ema-cross` enters on the EMA/EMA
cross, `breakout-retest` on a range breakout with an RSI gate, and
`support-bounce` on a range-low hold. Here the trigger is a price reclaim of
the fast EMA gated by trend + separation.

## Reproduce
Engine: BYTEX Engine 1.0.1 (repo commit as cloned 2026-12-21), .NET SDK 10.0.100.
Data: synthetic sample catalog generated locally by the examples project:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/limcongweng-volatility-ema-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/limcongweng-volatility-ema-pullback/backtest.json --output ./reports
```

`backtest.json`: SIM cash account, starting balances 1,000,000 USDT + 10 BTC,
20,000 synthetic 1-minute BTCUSDT bars, engine default fees/fills.
Validator output: `Volatility-gated EMA pullback: valid (0 warnings)`.

## Result (from `result.json`, USDT unless stated)
- Period 2025-01-01T00:01Z → 2025-01-14T21:20Z, 20,000 iterations.
- Orders 432; positions 124 (123 closed, 1 open at end); win rate 39.0%
  (48 winners / 75 losers); avg duration ~47 min.
- Ending USDT balance 975,625.48 (lower mainly because 0.25 BTC was still
  held open at the end; BTC balance 10 → 10.25).
- PnL −709.34 USDT (−0.07%): realized −773.56, unrealized +64.22.
- Fees 4,280.33 USDT; max drawdown 1,299.20 USDT (0.13%); profit factor 0.86.

Honest read: on this synthetic random-walk data the strategy roughly breaks
even before fees and loses after them — the gate cuts trade count sharply
versus faster settings, but no edge is claimed. Synthetic data does not
measure performance on a real venue.
