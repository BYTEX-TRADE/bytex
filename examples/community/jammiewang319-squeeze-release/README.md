# Squeeze release with ADX direction filter

Long-only community strategy for the DoraHacks **Community strategy** track.
Market: BTCUSDT spot (Binance), 4-hour bars, evaluated on bar close only.
No look-ahead: every condition reads completed bars.

## Idea

Volatility compression tends to resolve into a directional move, but most
band breakouts in a sideways market are noise. This strategy separates the
two events:

1. **Arm (the squeeze).** Bollinger Bands (20, 2) sit entirely inside the
   Keltner Channel (20, 1.5 x ATR(10)) — upper band below the Keltner upper,
   lower band above the Keltner lower — for at least **6 consecutive bars**.
   A `flow.latch` remembers that a real squeeze happened. Note the engine's
   Bollinger/Keltner nodes are computed on typical price
   ((high + low + close) / 3), which is the convention this document relies on.
2. **Release (the trigger).** The first close that crosses **above the upper
   Bollinger Band** while the latch is armed, **ADX(14) > 20** and
   **+DI > -DI**, so the expansion already has trend strength and an upward
   directional bias behind it.
3. **Disarm.** If price crosses below the Bollinger middle line before any
   release, the squeeze is treated as failed and the latch resets. The latch also resets
   (`resetOnPhaseEntry`) when the strategy returns to the entry phase after
   a position closes, so every entry needs a fresh squeeze — the strategy
   cannot chase a move that is already extended.

This differs from the shipped examples (EMA cross, range breakout-retest,
support bounce) and from a plain channel breakout: the entry is gated on a
*latched, multi-bar volatility-compression state*, not on the breakout bar
alone, and the ADX/+DI pair filters direction rather than overbought level.

## Risk rules

- One position at a time (`onlyWhenFlat`), long only, market entry.
- Size: **25% of the free quote balance** per trade (`percentOfBalance`).
- Stop: **2 x ATR(14)** below the fill. Target: **2R**.
- Trail: after +1R, the stop trails **2 x ATR(14)** behind the close and
  never loosens.
- Time stop: **60 bars** (10 days) — a squeeze release that has not worked
  in 10 days is closed.
- Cooldown: no new entry for **12 bars** (2 days) after a losing close.
- Daily-loss gate: no new entry once the UTC day's realised loss reaches
  **2% of the free balance**.

Parameters exposed for sweeps: `squeezeBars` (6), `adxMin` (20),
`stopAtr` (2), `targetR` (2), `sizePct` (25).

## Data

Binance public spot klines, BTCUSDT 4h, **2024-01-01 to 2025-12-31 UTC,
4,386 bars**, from the monthly archives at data.binance.vision. The data is
not redistributed here; `fetch_data.py` downloads the 24 monthly zips,
verifies each against `data-checksums.txt` (SHA-256), and merges them into
one CSV. (Binance switched the archive timestamps from milliseconds to
microseconds during this window; the script normalises both to ms.)

## Reproduce (from the repository root)

```sh
# 1. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jammiewang319-squeeze-release/strategy.json

# 2. Fetch and verify the data
python3 examples/community/jammiewang319-squeeze-release/fetch_data.py ./btcusdt-4h

# 3. Build the catalog (instrument definitions + bars)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./btcusdt-4h/btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate against the catalog, then backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jammiewang319-squeeze-release/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jammiewang319-squeeze-release/backtest.json \
  --output ./reports
```

`backtest.json`: cash account, 100,000 USDT starting balance, default
maker/taker fee model (instrument rates), document defaults pinned via
`parameterOverrides`. The engine writes `reports/<run-id>/result.json`;
that file is what belongs in this directory as `result.json`.

## Status of the evidence — read this first

**The engine backtest has been run for real** (GitHub Actions, ubuntu,
.NET SDK 10.0.100, 2026-12-25) and `result.json` in this directory is the
engine-generated `reports/squeeze-release-btcusdt-4h-2024-2025/result.json`
from that run. `documents validate` output:
`Squeeze release with ADX direction filter: valid (0 warnings)`.
Headline engine figures, copied from `result.json` — note the result is
**negative**; no profit is claimed:

| Engine backtest | Value |
| --- | --- |
| Period | 2024-01-01 to 2025-12-31 UTC, 4,386 bars |
| Orders / fills | 69 / 46 |
| Closed positions | 23 (11 winners, 12 losers, 47.8% win rate) |
| End balance | 99,210.91 USDT (-0.789%) |
| Fees | 1,142.70 USDT |
| Max drawdown | 4,379.63 USDT (4.31%) |
| Profit factor | 0.90 |
| Sharpe | -0.11 |

What *has* been run is an independent plain-Python re-implementation of the
same rules (`independent_check.py`, output in
`independent-check-result.json`), as a logic sanity check. It is **not** an
engine result: fills at the signal-bar close, stop checked before target
inside a bar, flat 0.1% fee per side, no slippage or partial fills. On the
4,386 bars above, 100,000 USDT start:

| Independent check (not the engine) | Value |
| --- | --- |
| End balance | 99,433.75 USDT (-0.57%) |
| Closed positions | 23 (10 winners, 43.5%) |
| Fees | 1,141.61 USDT |
| Max drawdown | 4,361.04 USDT |
| Profit factor | 0.929 |

Parameter neighbours in the same independent check (one change at a time):
`squeezeBars` 4 -> 100,213.75 (24 trades), 10 -> 100,995.26 (13);
`adxMin` 15 -> 98,479.58 (28), 25 -> 100,426.42 (14);
`stopAtr` 1.5 -> 101,544.85 (23), 2.5 -> 102,693.30 (22);
`targetR` 1.5 -> 98,865.35 (23), 3 -> 100,716.61 (23).
So the defaults sit near break-even in this check and the neighbourhood is
mixed — there is no strong edge claimed here, and with ~23 trades the sample
is small. The same independent check on 1-hour bars (2024-2025) loses about
6.3%, so the idea as parameterised is timeframe-sensitive and should not be
run on 1h bars. Raw backtest profit is not the point of this entry; the
point is a reproducible, risk-bounded squeeze-release document whose
behaviour a reviewer can re-run exactly.

## AI disclosure

AI tools were used to draft the strategy document, the fetch/independent
check scripts and this README, per the hackathon rules. The independent
check numbers above are real output from running `independent_check.py` on
the checksummed data on 2026-12-25. Engine validation/backtest figures
above are from a real GitHub Actions run on 2026-12-25 (ubuntu, .NET SDK
10.0.100); the engine result is negative (-0.789%) and is reported as-is.
