# Quiet trend reclaim

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon
(community strategy track). Long-only, BTCUSDT spot, 4-hour bars, JSON
strategy document (schema version 2.0), built only from built-in nodes.

## Idea

Most pullback entries buy weakness blindly. This one waits for proof that a
dip inside an uptrend has actually failed: price closes back above the low
of the prior 12-bar range after closing at or below the previous frame's
range low, while the slower trend is still up and momentum is neither washed
out nor hot. The entry is the reclaim, not the dip.

## Rules

- **Market / timeframe:** BTCUSDT in the SIM venue
  (`bx-market:v2/SIM/BTCUSDT`, mirroring Binance spot specs: tick 0.01,
  step 0.00001, min notional 5 USDT, 0.1% maker/taker fee — see
  `instrument-sim-btcusdt.json`), 240-minute bars, long only, one position
  at a time (`onlyWhenFlat`).
- **Trend gate:** close above EMA(50).
- **Reclaim trigger:** `cond.cross` of the close above `level.range`
  (lookback 12, `excludeCurrent: true`) low, confirmed at bar close.
- **Momentum band:** RSI(14) strictly between 35 and 60.
- **Sizing:** risk 0.5% of balance per trade (`riskPercent`), notional capped
  at 25% of balance.
- **Exit:** stop 1.25 × ATR(14) below the range low; target 3R; trail to
  breakeven after 1R; 72-bar (12-day) time stop.

All four entry conditions must hold on the same bar close
(`cond.all` chain). Parameters are declared in `strategy.json` with ranges,
so a sweep can vary trend period, range lookback, the RSI band, stop buffer
and risk percent without editing nodes.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | The version 2 strategy document. |
| `backtest.json` | Runnable backtest configuration (100,000 USDT cash start). |
| `result.json` | The engine's own result for `backtest.json`. |
| `instrument-sim-btcusdt.json` | SIM instrument definition used to build the catalog. |
| `data-checksums.txt` | SHA-256 checksums of the 36 source data archives. |

## Results (engine `result.json`, USDT)

Backtest period 2023-01-01 → 2025-12-31 (6,576 four-hour bars), starting
balance 100,000 USDT, 0.1% fee per side:

- Orders 89, fills 56, closed positions 28 (10 winners / 18 losers,
  win rate 35.7%)
- Ending balance **103,121.04 USDT** (+3,121.04, **+3.12%**)
- Max drawdown 3,022.79 USDT (2.92%), commissions 1,372.83 USDT
- Profit factor 1.35, Sharpe 0.31, expectancy +111.47 USDT per position

Honest notes on parameter selection: the first version of this entry ran
on hourly bars with a 0.75 × ATR stop and 2R target and **lost 7.60%**
over the same period, mostly to fees (134 trades, 6,398 USDT commissions).
Moving to 4-hour bars, a wider 1.25 × ATR stop and a 3R target was chosen
from a small in-sample sweep; the neighbouring settings (stop 1.0–1.75 ×
ATR, target 2–4R) were also positive on this period, but this is still
in-sample selection on 28 trades — treat the headline figure as evidence
the document runs and the risk rules behave, not as an expected return.

## Reproduce

Engine commit: `3019939dab7045b6fc9102ba1a93f1e6407f760e` (2026-12-31).
.NET SDK 10.0.405. Run from the repository root with this directory copied
to `examples/community/LiShuo1124-quiet-trend-reclaim/`.

1. Data: Binance public monthly spot klines, BTCUSDT 1h, 2023-01 through
   2025-12 (36 archives) from
   `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip`,
   each verified against its sibling `.zip.CHECKSUM` (SHA-256; the 36
   checksums are in `data-checksums.txt`). Spot archives from 2025-01 use
   microsecond timestamps, earlier files milliseconds; normalise to
   unix_ms, then aggregate to 4-hour bars aligned to UTC 00/04/08…
   boundaries (open = first open, high/low = extremes, close = last close,
   volume = sum), giving 6,576 bars in a CSV with columns
   `timestamp,open,high,low,close,volume`. One source hour is missing
   (2023-03-24 13:00 UTC), so that 4-hour bar aggregates 3 hourly bars.
   The data itself is not redistributed here.
2. Build the catalog and validate:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/LiShuo1124-quiet-trend-reclaim/instrument-sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/240/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/LiShuo1124-quiet-trend-reclaim/strategy.json --catalog ./catalog
# -> Quiet trend reclaim: valid (0 warnings)
```

3. Run the backtest; `reports/quiet-trend-reclaim/result.json` should match
   the submitted `result.json` figures above:

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/LiShuo1124-quiet-trend-reclaim/backtest.json --output ./reports
```

## AI disclosure

This strategy document and README were drafted with AI assistance, per the
hackathon rules allowing AI tools as long as the result is run and works.
Validation and the backtest were run for real on the commit above and the
outputs are quoted as produced.
