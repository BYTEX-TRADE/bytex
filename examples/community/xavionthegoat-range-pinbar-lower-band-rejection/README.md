# Range pin-bar rejection at the lower Bollinger band

Community strategy entry for the DoraHacks Bytex hackathon (Community strategy
track). Long-only, BTCUSDT spot, 1-hour bars, JSON strategy document
(schema 2.0), no engine code changes.

## Idea

Mean reversion that refuses to trade in a trend. Three conditions must agree
the market is ranging and stretched: ADX(14) below 18 (no trend worth
respecting), CCI(20) below −100 (price far below its mean in mean-deviation
terms), and the close within 0.5% of the lower Bollinger band. The entry
trigger is not the stretch itself but a bullish pin bar rejecting that band
(lower wick ≥ 75% of the bar's range, body ≤ 25%) — evidence sellers pushed
price down and were refused, rather than catching a falling knife on the
first touch.

## Rules

Entry (all must hold on the bar close):

- Bullish pin bar (`cond.pattern.pinBar`, wickRatio 0.75, bodyMax 0.25)
- ADX(14) < 18 (`adxMax`)
- CCI(20) < −100 (`cciMax`)
- |close − lower Bollinger band(20, 2σ)| ≤ 0.5% (`ind.distance`, percent)

Exit / risk (`risk.exit`):

- Stop: lower band − 1 × ATR(14), computed by `ind.math` nodes and wired
  into both the order's `stop` input (required for `riskPercent` sizing —
  without it nothing is sent) and the exit node's `stopLevel`
- Target: the upper Bollinger band (`target.unit = level`, full range traverse)
- No trail; time stop 72 bars
- Sizing: risk 0.4% of balance to the stop, notional capped at 15% of balance
- One position at a time (`onlyWhenFlat`, entry/manage phases)

## Evidence

Engine backtests (v1 and v2) are reported at the end of this README; `result.json` in this folder is the v2 engine output. An independent Python reference simulator was also run on synthetic data during development — those numbers only show the logic trades and exits as specified, and are not a performance claim.

## Reproduce

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xavionthegoat-range-pinbar-lower-band-rejection/strategy.json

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
  --config examples/community/xavionthegoat-range-pinbar-lower-band-rejection/backtest.json \
  --output ./reports
# attach reports/<run-id>/result.json to this directory before submitting
```

`backtest.json`: BINANCE cash account, 100,000 USDT starting balance, 1h
BTCUSDT bars from `./catalog`. Record the engine commit, the data window and
the archive checksums in the PR description.

## Limitations

- The payoff structure (midline target vs band-plus-ATR stop) needs a high
  win rate to clear fees; the synthetic run does not achieve it.
- ADX < 22 can still precede a trend break; the stop below the band is the
  only protection and it will be hit in those cases.
- Parameters are textbook defaults, not fitted to any dataset.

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

- Positions: 116 closed, win rate 29.3% (34W/82L)
- PnL: -8,565.59 USDT (-8.57%), ending balance 91,434.41 USDT
- Fees paid: 5,565.08 USDT; max drawdown 8,913.81 (8.88%)
- Profit factor 0.25, Sharpe -2.80

This strategy **lost money** on this window, and fees are a large share of
the loss: position sizing targets a 25%-of-balance notional cap, so every
round trip pays roughly 0.2% of a large notional. The result is reported
as-is; parameters were textbook defaults, not fitted, and no cherry-picked
window is used. Treat this as a working, validated document with negative
evidence, not as a profitable system.

## v2 revision (2026-12-22, after the v1 engine run above)

v1 lost -8.57% (PF 0.25, 116 trades, fees 5,565.08 USDT). Diagnosis: the
midline target was small relative to the stop distance and fees, and the
entry filters admitted too many weak rejections in markets that were not
really ranging.

v2 changes (same full 2025-01→2026-11 data): stricter ranging/oversold
gates (ADX < 18, CCI < -100, within 0.5% of the band), stronger pin bar
(wick ≥ 75%, body ≤ 25%), stop widened to band − 1xATR, target moved to
the upper band (full range traverse instead of the midline), time stop
48→72 bars, risk 0.5→0.4%, notional cap 25→15%. Six variants were
evaluated on the full period; this was the best of them and it still
loses — the honest conclusion is this idea has no demonstrated edge on
BTCUSDT 1h in this window.

v2 engine result (same setup as v1; `result.json` is now the v2 output,
`documents validate`: valid, 0 warnings):

- Positions: 22 closed, win rate 40.9% (9W/13L)
- PnL: -1,066.46 USDT (-1.07%), ending balance 98,933.54 USDT
- Fees paid: 654.30 USDT; max drawdown 1,655.07 (1.65%)
- Profit factor 0.44, Sharpe -0.97

Submitted, if at all, as a documented negative result — not a profitable
system.
