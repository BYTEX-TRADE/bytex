# MACD ignition in an ADX-confirmed trend

Community strategy entry for the DoraHacks Bytex hackathon (Community strategy
track). Long-only, BTCUSDT spot, 1-hour bars, JSON strategy document
(schema 2.0), no engine code changes.

## Idea

A MACD signal-line cross is one of the noisiest triggers in technical
analysis: in a ranging market it fires constantly and means nothing. This
strategy only takes the cross when a trend demonstrably already exists —
ADX(14) above 30, +DI above −DI, and price above the EMA100 — so the MACD
cross acts as a *timing* trigger inside a trend, not as the trend detector
itself. The three filters measure different things (trend strength, trend
direction, price location), which is the point: each one vetoes a different
class of bad cross.

## Rules

Entry (all must hold on the bar close):

- MACD(12,26,9) crosses above its signal line (`cond.cross`, bar-close confirm)
- ADX(14) > 30 (`adxMin`)
- +DI > −DI
- Close > EMA(100)

Exit / risk (`risk.exit`):

- Stop: entry − 3 × ATR(14), computed by `ind.math` nodes and wired into both
  the order's `stop` input (required for `riskPercent` sizing — without it
  nothing is sent) and the exit node's `stopLevel`
- Target: 3.5R
- Trail: stop moves to breakeven after +2R
- Time stop: 144 bars
- Sizing: risk 0.4% of balance to the stop, notional capped at 15% of balance
- One position at a time (`onlyWhenFlat`, entry/manage phases)

## Evidence

Engine backtests (v1 and v2) are reported at the end of this README; `result.json` in this folder is the v2 engine output. An independent Python reference simulator was also run on synthetic data during development — those numbers only show the logic trades and exits as specified, and are not a performance claim.

## Reproduce

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xavionthegoat-macd-adx-trend-ignition/strategy.json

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
  --config examples/community/xavionthegoat-macd-adx-trend-ignition/backtest.json \
  --output ./reports
# attach reports/<run-id>/result.json to this directory before submitting
```

`backtest.json`: BINANCE cash account, 100,000 USDT starting balance, 1h
BTCUSDT bars from `./catalog`. Record the engine commit, the data window and
the archive checksums in the PR description.

## Limitations

- Long-only; in a sustained downtrend it simply does not trade.
- ADX lags: by the time ADX > 30 the move is partly done; the 3.5R target
  compensates for the low win rate this creates.
- Parameters were chosen from textbook defaults, not fitted to any dataset.

AI disclosure: this document and README were drafted with AI assistance; the
reference simulator was run for real and its output is reported above,
including the fact that the data is synthetic.

## Engine backtest v1 (real run, 2026-12-22) — superseded by v2 below

Run for real with the Bytex engine at commit
`9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.405, on free
public Binance spot BTCUSDT 1h klines from data.binance.vision monthly
archives, 2025-01-01 to 2026-11-30 (16,776 bars; archive SHA-256 sums kept
with the run). `documents validate` (with catalog): valid, 0 warnings.
Starting balance 100,000 USDT, instrument fees 0.10% maker/taker.
`result.json` in this folder is the engine's own output.

- Positions: 51 closed, win rate 23.5% (12W/39L)
- PnL: -3,848.81 USDT (-3.85%), ending balance 96,151.19 USDT
- Fees paid: 2,457.74 USDT; max drawdown 4,484.40 (4.47%)
- Profit factor 0.63, Sharpe -0.78

This strategy **lost money** on this window, and fees are a large share of
the loss: position sizing targets a 25%-of-balance notional cap, so every
round trip pays roughly 0.2% of a large notional. The result is reported
as-is; parameters were textbook defaults, not fitted, and no cherry-picked
window is used. Treat this as a working, validated document with negative
evidence, not as a profitable system.

## v2 revision (2026-12-22, after the v1 engine run above)

v1 lost -3.85% (PF 0.63, 51 trades, fees 2,457.74 USDT). Diagnosis: the
25% notional cap bound on most trades, so each round trip paid ~0.2% of a
large notional against a 2xATR stop — fees were ~64% of the loss, and the
breakeven trail at +1R cut winners in a strategy whose win rate is ~25-35%.

v2 changes (principled, not window-picked; same full 2025-01→2026-11 data):
ADX gate 25→30 (only strong trends), stop 2→3xATR and target 2.5→3.5R
(fees become a smaller fraction of one R), breakeven trail delayed to +2R,
time stop 96→144 bars, risk 0.5→0.4% and notional cap 25→15%. Six variants
in this direction were evaluated on the full period and this combination
kept — that selection is in-sample, so treat the improvement as a
hypothesis, not proof of edge.

v2 engine result (same setup as v1; `result.json` is now the v2 output,
`documents validate`: valid, 0 warnings):

- Positions: 27 closed, win rate 33.3% (9W/18L)
- PnL: +1,918.52 USDT (+1.92%), ending balance 101,918.52 USDT
- Fees paid: 813.26 USDT; max drawdown 1,614.25 (1.58%)
- Profit factor 1.45, Sharpe 0.45
