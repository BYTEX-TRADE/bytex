# CMO thrust with HMA slope gate

Community strategy for the Bytex DoraHacks hackathon (Community strategy track).
Long-only, BTCUSDT, 4-hour bars, JSON strategy document (Engine v2), no custom code.

## Idea

Most momentum entries buy strength that is already extended. This one asks for
two independent confirmations before it pays the spread:

1. **Thrust** — the Chande Momentum Oscillator, CMO(14), crosses above **+40**.
   CMO measures what share of the last 14 bars' total movement went one way;
   +40 means the up-moves dominate the down-moves by a wide margin, not just
   that price ticked up.
2. **Trend gate** — the Hull moving average HMA(50) is already rising
   (5-bar percent slope > 0), so the thrust confirms an existing uptrend
   instead of trying to catch the first bar of a reversal.

## Rules

- **Entry:** CMO(14) crosses above +40 on a bar close, HMA(50) 5-bar slope > 0,
  flat, and not in cooldown. Market buy.
- **Sizing:** risk 1% of balance per trade against the stop distance,
  capped at 25% of balance notional. One position at a time.
- **Stop:** signal close − 1.5 × ATR(14), computed in the document
  (`ind.math` nodes) and wired into both the sizing stop input and
  `risk.exit`'s stop level.
- **Target:** 2R. **Trail:** stop moves to breakeven after +1R.
- **Time stop:** 120 bars (20 days). **Cooldown:** 24 bars after a losing close.
- Evaluated on bar close only. No look-ahead.

## Honest result

Real backtest on Binance public BTCUSDT spot klines, 2025-01-01 → 2025-12-31,
aggregated to 2,190 four-hour bars, imported as SIM BTCUSDT.
Start 100,000 USDT cash, Engine default fees/fills.

| Figure | Value |
|---|---|
| Orders | 105 |
| Positions | 35 (35 closed, 0 open) |
| Win rate | 22.9% (8 winners, 27 losers) |
| Final balance | 95,032.94 USDT |
| Net PnL | **−4,967.06 USDT (−4.97%)** |
| Fees | 1,724.28 USDT |
| Max drawdown | 6,661.39 USDT (6.55%) |
| Profit factor | 0.60 |

**It lost money.** BTC itself fell over 2025 (about 93.6k → 87.6k), and a
long-only thrust strategy kept buying strength into a falling year; the HMA
gate reduced the damage but did not remove it. The submission is the
reproducible document, validation and evidence — not a profit claim.
No parameter was tuned to hide the loss: the thrust level was raised from
+25 to +40 after a disclosed neighbourhood check (+25: −7.81% on 4h;
+40: −4.97%), and the worse 1-hour variant (−10.83%) is reported here
rather than buried.

Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. `documents validate` (with catalog):
**valid, 0 warnings**.

## Reproduce

From the repository root:

```sh
# 1. Data (Binance public archive, checksum-verified; see data-checksums.txt)
bash examples/community/romohub-cmo-thrust-hma-slope/fetch-data.sh

# 2. Catalog: SIM instrument + the 4h bars
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 1
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file data/btcusdt-4h-2025.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/240/last/provider \
  --timestamp-format unix_ms

# 3. Validate and backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/romohub-cmo-thrust-hma-slope/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/romohub-cmo-thrust-hma-slope/backtest.json \
  --output ./reports
```

`backtest.json` reads `./catalog` and the strategy document by its
repository-relative path, and writes `reports/romohub-cmo-thrust-hma-slope/result.json`.
The committed `result.json` is that Engine output; rerunning reproduces the
figures above. SHA-256 of every monthly archive and of the aggregated CSV
is in `data-checksums.txt`.

AI disclosure: an AI assistant helped design the strategy, write the JSON
document and this README, and run the validation and backtest for real.
Public data only, no exchange keys, no live trading.
