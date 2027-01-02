# Momentum dual-entry with capped stake sizing (4h, long-only)

Original community strategy document (JSON, Engine document format v2).
One instrument (BTCUSDT spot, `bx-market:v2/SIM/BTCUSDT`), one position at
a time, 4-hour bars.

## Trading idea

Buy strength, but only size up when several independent quality signals
agree. Two long entries:

- **Entry A — momentum continuation:** ROC(150) >= +1.5%, RSI(14) >= 50,
  z-score(24) >= 1.0, close above EMA(125) and at most 18% above it.
- **Entry B — strong-trend pullback:** ROC(150) >= +8%, RSI(2) <= 65,
  close above EMA(125), ADX(14) >= 15. Entry B is a small "shield"
  position, not a main bet.

## Position sizing and risk

Signal quality is scored 0-3 (one point each: z-score(24) >= 1.7,
RSI(14) inside 55..73, ADX(14) < 26). Zero points is not traded.

- Entry A stake (% of free balance): 1 point: 20% if distance above
  EMA(125) <= 8%, else 1%. 2 points: 20% if distance >= 6%, else 12%.
  3 points: 30%.
- Entry B stake: 0.35% / 1.05% / 3.5% by quality points.
- Hard maximum stake: 30% of free balance (also `max=30` on the stake
  parameters). Average stake in research: ~13.2%.

Exits per branch: 5.6xATR stop, 10R target with breakeven trail after
0.5R, except entry A tier 2 (6R target, breakeven after 0.3R) and entry B
(breakeven after 0.1R). 42-day time stop (252 4h bars), 21-bar cooldown.

## Engine result (result.json)

Run on the official Engine (commit
`0d9470cd9988c7e00a25ac668cf1ea1655908b67`, Engine 1.0.2) with real
Binance BTCUSDT data: 1-minute bars 2023-01-01 to 2026-11-30 plus the
matching 4-hour series (signals; includes 2022 warm-up bars). Note:
Engine 1.0.2 fills orders on the 4-hour series during the 2022 warm-up
period, unlike the earlier engine commit, so positions open from
2022-02; figures below are the exact 1.0.2 re-run. Starting balance
10,000 USDT, cash account, instrument fees 0.10% maker/taker.

Checkable figures (USDT): **59 closed positions, 12 winners / 47 losers
(20.3% win rate), final balance 13,128.38 USDT (+31.28%), realized PnL
+3,128.38, fees 215.52, max drawdown 1,149.89 (10.93%), profit factor
3.55, expectancy 53.02.**

Honesty note: parameters were selected on 2023-2026 BTC/ETH/SOL research
data, so this in-sample engine result is not evidence of future returns.
The strategy is long-only momentum; it will sit out or lose in sideways
and bear regimes, and most trades lose — the profile depends on a
minority of large winners (10R targets).

## Reproduce

Data: Binance Vision monthly spot klines (public, no subscription):
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-YYYY-MM.zip`
for 2023-01..2026-11. Concatenate to `btcusdt-1m.csv` with header
`timestamp,open,high,low,close,volume` (timestamp in unix ms; convert
microsecond timestamps in later files by dividing by 1000). The CSV used
for `result.json` (2,059,120 rows) has SHA-256
`cade213017fc7bc4b0739c4ba29e2e08a763713dc0e8cc55809c59e8de63ded9`.
Derive the 4-hour CSV by aggregating the 1-minute bars into UTC 4-hour
buckets (open=first, high=max, low=min, close=last), including 2022
months for indicator warm-up.

```sh
# from the repository root; catalog-real starts as a copy of ./catalog
# (for the SIM/BTCUSDT instrument definition)
cp -r ./catalog ./catalog-real
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog-real \
  -f btcusdt-1m.csv -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog-real \
  -f btcusdt-4h.csv -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/saired-explora-momentum-dual-entry/strategy.json \
  --catalog ./catalog-real
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/saired-explora-momentum-dual-entry/backtest.json \
  --output ./reports
```

Validation output: `valid (0 warnings)`. The backtest writes
`reports/saired-momentum-dual-entry-real/result.json`.

Note on `result.json` size: the Engine samples equity every minute
(~190 MB). The submitted file downsamples `equityCurves` to one point per
4 hours; every summary figure above is byte-identical to the Engine run.
