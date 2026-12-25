# Squeeze freshness MFI reclaim (BTCUSDT, 4h, long only)

## Idea

Most compression breakouts fail because the "breakout" is just noise inside a
stale range. This strategy requires three independent things to agree before
it buys the first close back above the Bollinger middle band:

1. **Compression** — Bollinger Bands (20, 2σ) sit entirely inside the Keltner
   Channel (EMA20 ± 2×ATR10): realised volatility is low relative to range
   volatility, so there is energy stored rather than already spent.
2. **Freshness** — Aroon-Up (25) ≥ 72: the 25-bar high was made recently, so
   the trend leg is young, not a months-old high being revisited.
3. **Flow not exhausted** — Money Flow Index (14) between 45 and 68: volume-
   weighted flow has recovered from the pullback but is not yet overbought.

The trigger is the close crossing above the Bollinger middle band on a 4h
bar close (no intra-bar evaluation, no look-ahead: every indicator is as of
the bar close that fires the entry).

This is not a parameter change of the shipped examples: `ema-cross` is a
two-EMA cross, `breakout-retest` buys a range-high break with an RSI cap, and
`support-bounce` buys near a range low. None of them gates on
Bollinger-inside-Keltner compression, Aroon freshness, or an MFI band.

## Risk rules

- Sizing: 0.5% of balance risked (`riskPercent`, stop reference = Bollinger
  lower band wired to `buy:stop`), capped at 20% of balance notional.
  One position at a time (`onlyWhenFlat`), long only.
- Stop: entry − 1.5×ATR(14). Target: 2R. Trail to breakeven after 1R.
- Time stop: 48 bars (8 days). Cooldown: 12 bars after a losing close.

## Files

- `strategy.json` — Engine v2 strategy document.
- `backtest.json` — runnable backtest configuration (100,000 USDT cash,
  BINANCE BTCUSDT 4h bars from `./catalog`, paths relative to repo root).
- `sim.py` / `synthetic-result.json` — an independent Python reference
  simulator and its output on **synthetic** seeded data. This is a logic
  sanity check only; it is not engine output and not live-market evidence.
- `result.json` — the Engine's own backtest result for `backtest.json`
  (added from the actual engine run; see reproduction below).

## Reproduce

Requires the .NET 10 SDK. From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/taoy1513-art-squeeze-freshness/strategy.json

# Prepare a catalog with BINANCE BTCUSDT 4h bars, e.g. fetch instruments
# and import a CSV of public Binance spot klines (timestamp,open,high,low,close,volume):
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/taoy1513-art-squeeze-freshness/backtest.json \
  --output ./reports
# Engine writes reports/<run-id>/result.json; that file is committed here as result.json.
```

## Synthetic sanity check (not the headline result)

`python3 sim.py` on 6,000 seeded regime-switching synthetic 4h bars
(100,000 USDT, 0.1% fee per side, stop checked before target within a bar):
32 closed positions, 28.1% win rate, profit factor 1.10, ending balance
100,455.08 USDT, max drawdown 1,807.10 USDT. Synthetic data proves the
logic fires and the risk rules bind; it says nothing about live BTCUSDT.
The engine backtest on real klines is the evidence that counts.

## AI disclosure

Drafted with AI assistance (strategy document, simulator, README), per the
hackathon rules allowing AI tools when the result is actually run and
verified. Validation/backtest numbers quoted for the engine come from real
runs, not estimates.

## Engine backtest (real data)

Run 2026-12-25 with the Bytex engine (commit
0cc833dadc17d5e616a2109f1c7f184541184ab8, .NET SDK 10.0.405) on Binance
public BTCUSDT 4h klines from data.binance.vision monthly archives,
2024-12-01 to 2026-11-30 20:00 UTC, 4,380 bars (CSV sha256
5358d6df4ee83b425a4c2201cc3bbca9ecac89e4a63ecc0620ceddf8fc74699a).
`documents validate`: valid (0 warnings). Result (`result.json`, engine
output): 57 orders, 19 closed positions, 36.8% win rate,
100,000 -> 100,574.85 USDT (+0.57% after 684.99 USDT fees),
max drawdown 1,897.40 USDT (1.86%), profit factor 1.14, Sharpe 0.18.
Modest and fee-sensitive; reported as run, not tuned to this window.
