# Validation protocol

1. Validate `strategy.json` with the Bytex document validator / CI path
   for community strategies.
2. Pre-declare the data range in `backtest.json` before running; do not
   move the range after seeing results.
3. Run the backtest exactly as pinned: 15-minute `SIM/BTCUSDT`, 288-bar
   warmup, 5 bps fees, 2 bps slippage, 1-bar latency, next-bar-open fills.
4. Record in `result.json`: commit SHA, exact command, engine version,
   data range, bar count, trade count, net return, max drawdown and
   exposure. Report losing periods as-is.
5. Re-run once and confirm identical output (deterministic seed 42).

Until step 4 is done, this packet must be treated as unvalidated research
and `result.json` stays `not_run`.
