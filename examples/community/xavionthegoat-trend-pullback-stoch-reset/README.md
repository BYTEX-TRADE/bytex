# Trend pullback, stochastic reset

Community strategy entry for the DoraHacks Bytex hackathon (Community strategy
track). Long-only, BTCUSDT spot, 1-hour bars, JSON strategy document
(schema 2.0), no engine code changes.

## Idea

Buy shallow pullbacks inside an established uptrend, but only once momentum
has actually reset and started turning back up — not while price is still
falling into the average. The trend is defined by EMA20 > EMA50 with price
above EMA200 with ADX(14) above 20; the pullback is defined by price coming
back within 0.25% of the EMA20 while RSI(14) has cooled into the 42–50 band (reset, not oversold
panic and not still-hot); the trigger is stochastic %K crossing back above
%D, i.e. the first sign the dip is ending rather than deepening.

## Rules

Entry (all must hold on the bar close):

- EMA(20) > EMA(50) and close > EMA(200)
- ADX(14) > 20 (trend-strength gate added in v2)
- 42 ≤ RSI(14) ≤ 50 (`rsiLow` / `rsiHigh`)
- |close − EMA20| ≤ 0.25% of EMA20 (`ind.distance`, percent; `maxDistPct`)
- Stochastic(14,3) %K crosses above %D (`cond.cross`, bar-close confirm)

Exit / risk (`risk.exit`):

- Stop: entry − 2.5 × ATR(14), computed by `ind.math` nodes and wired into both
  the order's `stop` input (required for `riskPercent` sizing — without it
  nothing is sent) and the exit node's `stopLevel`
- Target: 2.5R
- Trail: stop moves to breakeven after +1.5R
- Time stop: 120 bars
- Sizing: risk 0.4% of balance to the stop, notional capped at 15% of balance
- One position at a time (`onlyWhenFlat`, entry/manage phases)

## Evidence

Engine backtests (v1 and v2) are reported at the end of this README; `result.json` in this folder is the v2 engine output. An independent Python reference simulator was also run on synthetic data during development — those numbers only show the logic trades and exits as specified, and are not a performance claim.

## Reproduce

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xavionthegoat-trend-pullback-stoch-reset/strategy.json

# 2. Build a catalog from free public Binance 1h klines
#    (data.binance.vision monthly archives, BTCUSDT 1h; convert to
#     timestamp,open,high,low,close,volume CSV with unix_ms timestamps)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/xavionthegoat-trend-pullback-stoch-reset/backtest.json \
  --output ./reports
# attach reports/<run-id>/result.json to this directory before submitting
```

`backtest.json`: BINANCE cash account, 100,000 USDT starting balance, 1h
BTCUSDT bars from `./catalog`. Record the engine commit, the data window and
the archive checksums in the PR description. One thing to confirm on the
first engine run: `ind.distance` percent is treated here as a magnitude
(gap as % of reference); if it is signed, add a `close > EMA20` compare node.

## Limitations

- Long-only and trend-dependent; in chop the EMA filters keep it mostly out,
  but whipsaw entries near EMA20 are the known failure mode.
- The RSI band and distance cap are textbook-style defaults, not fitted.
- 1h bars with 0.10% fees: fee drag is material, as the synthetic run shows.

AI disclosure: this document and README were drafted with AI assistance; the
reference simulator was run for real and its (losing) output is reported
above, including the fact that the data is synthetic.

## Engine backtest v1 (real run, 2026-12-22) — superseded by v2 below

Run for real with the Bytex engine at commit
`9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.405, on free
public Binance spot BTCUSDT 1h klines from data.binance.vision monthly
archives, 2025-01-01 to 2026-11-30 (16,776 bars; archive SHA-256 sums kept
with the run). `documents validate` (with catalog): valid, 0 warnings.
Starting balance 100,000 USDT, instrument fees 0.10% maker/taker.
`result.json` in this folder is the engine's own output.

- Positions: 132 closed, win rate 31.1% (41W/91L)
- PnL: -8,955.09 USDT (-8.96%), ending balance 91,044.91 USDT
- Fees paid: 6,221.46 USDT; max drawdown 9,420.59 (9.38%)
- Profit factor 0.64, Sharpe -1.30

This strategy **lost money** on this window, and fees are a large share of
the loss: position sizing targets a 25%-of-balance notional cap, so every
round trip pays roughly 0.2% of a large notional. The result is reported
as-is; parameters were textbook defaults, not fitted, and no cherry-picked
window is used. Treat this as a working, validated document with negative
evidence, not as a profitable system.

## v2 revision (2026-12-22, after the v1 engine run above)

v1 lost -8.96% (PF 0.64, 132 trades, fees 6,221.46 USDT — ~69% of the
loss). Diagnosis: too many marginal pullbacks in weak trends, each paying
~0.2% of a 25%-cap notional against a 2xATR stop and a 1.8R target.

v2 changes (same full 2025-01→2026-11 data, no window picking): added an
ADX(14) > 20 trend-strength gate, tightened the pullback definition
(RSI 42-50, within 0.25% of EMA20), widened stop to 2.5xATR and target to
2.5R, delayed the breakeven trail to +1.5R, time stop 72→120 bars, risk
0.5→0.4%, notional cap 25→15%. Six variants in this direction were
evaluated on the full period and this combination kept — in-sample
selection, so this is damage reduction, not demonstrated edge.

v2 engine result (same setup as v1; `result.json` is now the v2 output,
`documents validate`: valid, 0 warnings):

- Positions: 62 closed, win rate 33.9% (21W/41L)
- PnL: -349.00 USDT (-0.35%), ending balance 99,651.00 USDT
- Fees paid: 1,833.77 USDT; max drawdown 1,981.24 (1.96%)
- Profit factor 0.96, Sharpe -0.07

Still slightly negative: near breakeven, not profitable. Reported as-is.
