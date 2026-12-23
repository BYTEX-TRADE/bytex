# Benchmark (comparison only, not the submission)

The shipped EMA-cross example document
(`src/Bytex.Documents/Examples/ema-cross.json`, defaults fast=10, slow=30,
size=0.5 BTC) with only the instrument changed to BINANCE BTCUSDT and the
bar step to 5 minutes, run on the same data, window, venue, and starting
balance (100,000 USDT) as the submitted strategy in the parent directory.

- `ema-cross.json` — the adapted benchmark document.
- `backtest.json` — runnable config (same catalog/data as the parent).
- `result.json` — engine output: 512 positions (511 closed, 1 open),
  win rate 12.9%, PnL −49,172.53 USDT (−49.17%), fees 39,500.74 USDT,
  max drawdown 49.90%.

Sizing differs from the submission (fixed 0.5 BTC vs risk-based with a 25%
ceiling), so this is an activity/fee contrast on the same bars, not an
apples-to-apples return comparison. The config to rerun for the submission
is `../backtest.json`.
