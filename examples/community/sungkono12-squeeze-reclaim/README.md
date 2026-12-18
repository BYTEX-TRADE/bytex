# Squeeze reclaim (BTCUSDT 4h)

Long-only mean-reversion-within-trend strategy for the community strategy track.
The idea: a compressed Bollinger band marks a quiet market; instead of chasing a
breakout through the upper band (which my reference check showed loses money on
this window), the strategy waits for price to dip under the middle band inside an
EMA50 uptrend and reclaim it, with money-flow and trend-strength confirmation.

## Rules

- Market: BTCUSDT, 4h candles, long only, one position at a time.
- Entry (all must hold on the signal bar):
  - Bollinger(20, 2) width ratio below 0.05 for 3 consecutive bars (squeeze).
  - Close crosses back above the Bollinger middle band.
  - Close above EMA50 (uptrend filter).
  - MFI(14) above 55, ADX(14) above 20, ROC(10) above 0.
- Sizing: risk 1% of balance per trade, capped at 25% of balance notional.
- Exit: stop 1.5 x ATR(14) under entry, target 2R, stop moved to breakeven
  after 1R, time stop after 42 bars (7 days).

## Files

- `strategy.json` — Engine version 2 strategy document (18 nodes).
- `backtest.json` — Engine backtest configuration: BINANCE cash venue,
  100,000 USDT, BTCUSDT 4h bars from `./catalog`.
- `reference_backtest.py` — independent Python re-implementation over public
  OKX BTC-USDT 4h candles (no key needed).

## Reproduce

Validate the document, then run the backtest from the repository root once a
catalog with BTCUSDT 4h bars is prepared:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sungkono12-squeeze-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sungkono12-squeeze-reclaim/backtest.json --output ./reports
```

Reference check (public data, 2025-01-01 to 2026-12-01):

```sh
python3 examples/community/sungkono12-squeeze-reclaim/reference_backtest.py
# bars=4194 trades=12 wins=4 final=100719.74 USDT max_drawdown=976.20 USDT profit_factor=1.283
```

Reference assumptions: next-bar-open fills, 0.1% fee per side, conservative
intrabar order (stop checked before target). The breakout variant of the same
gates lost money on this window (final about 95.6k USDT), which is why the
submitted entry is the reclaim variant; both numbers are from the same script
logic. Twelve trades is a small sample: treat the result as a sanity check,
not evidence of an edge.

No `result.json` is included: my sandbox test host cannot connect, so I did
not fabricate engine output. CI validates the document and config shapes; the
command above produces `reports/sungkono12-squeeze-reclaim/result.json`.

AI disclosure: an AI assistant helped design the strategy, write the JSON and
the reference check. Public data and backtest only, no exchange keys, no live
trading.
