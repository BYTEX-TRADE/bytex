# Range midpoint reclaim — BTCUSDT 1h

Entrant: jin0502. Directory: `examples/community/jin0502-range-midpoint-reclaim/`.

A long-only community strategy for the Bytex engine: buy when EMA(8)
crosses above the midpoint of the prior 30-bar Donchian range
(`excludeCurrent`, so the current bar cannot move its own trigger).
Market: Binance spot BTCUSDT, hourly (60-minute) bars, instrument
`bx-market:v2/BINANCE/BTCUSDT`, candle series
`bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider`.

Entry and exit: entry at the reclaim cross; exit on a 1.5% stop, a 4.5%
target (3R), or a 120-bar (5-day) time stop, whichever comes first.
Position sizing and risk: 25% of balance per position, long only, one
position at a time (`onlyWhenFlat`). The document is `strategy.json`
(schema version 2.0, id `range-midpoint-reclaim`); parameters EMA 8,
Donchian 30, stop 1.5%, target 4.5%, size 25% are the document defaults
and are not overridden in `backtest.json`. An independent custom
indicator, Range Compression Ratio (`indicator.json` / `indicator.cs`),
is included and the strategy does not depend on it.

## Headline result — real data, engine backtest

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, configuration
`backtest.json`, result `result.json` in this directory. All figures
below are copied exactly from `result.json` (currency USDT):

| Figure | Value |
|---|---:|
| Period | 2023-01-01T00:00:00Z to 2025-12-31T23:00:00Z (26,303 hourly bars) |
| Starting balance | 100000 USDT |
| Ending balance | 100276.66404704 USDT |
| Total PnL | 276.66404704 USDT |
| Return | 0.27666404704 % |
| Closed positions | 372 (115 winners, 257 losers, 0 open) |
| Win rate | 0.30913978494623656 |
| Total commissions | 19291.42051256 USDT |
| Maximum drawdown | 11393.37650182 USDT (10.202715469450334 %) |
| Profit factor | 1.0025014996825126 |
| Sharpe ratio | 0.041045241071084856 |
| Orders | 1147 |

Honest read: on real BTCUSDT hourly data the rule is essentially
breakeven after 0.1%-per-side fees — commissions of 19291.42051256 USDT
consume nearly all of the gross edge, and the profit factor is
1.0025014996825126. This is not a claim of live profitability. The
named improvement is a downtrend defence (for example only reclaiming
when price is above a slow EMA); it is not in this entry, so the
figures above are the audited rule as submitted.

## Secondary result — synthetic simulator (not the headline)

`sim.py` + `results.json` are a deterministic local simulator on
20,000 synthetic hourly bars (seed 20261220, regime blocks), included
for regime behaviour only and labelled synthetic wherever used:
base variant 265 trades, win rate 35.1%, PnL +16031.19 USDT (+16.03%),
final balance 116031.19 USDT, maximum drawdown 16498.77 USDT, profit
factor 1.2. Synthetic figures are not comparable to the real-data
headline above; see `BACKTEST.md` for losing and winning regime blocks
side by side. Reproduce with `python3 sim.py`.

## Data

Real data: Binance spot BTCUSDT 1h klines, monthly archives
2023-01 through 2025-12 from the public Binance archive
(`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`),
36 files `BTCUSDT-1h-YYYY-MM.zip`, each verified against its published
`.CHECKSUM`; the 36 zip SHA-256 values are recorded in
`DATA_SHA256SUMS`. The merged CSV used for the catalog import
(columns `timestamp,open,high,low,close,volume`, timestamp in unix
milliseconds; 2025 archive files carry microsecond timestamps and were
divided by 1000) has 26,303 bars and SHA-256
`52947ebc7edbc4a246dc8e70959e67cc5927692e55e4e7605e97f1a89472de52`.
One 2-hour gap exists in the source archive (2023-03-24, one missing
hourly bar); no bars were fabricated. Data is not redistributed in
this directory; the commands below re-acquire it.

## Reproduce

Requires the .NET 10 SDK. From a clean checkout:

```sh
git clone https://github.com/BYTEX-TRADE/bytex.git
cd bytex
git checkout a0e400c3438e29dd0839bca6b081491c097606b2
# place this directory at examples/community/jin0502-range-midpoint-reclaim/

mkdir -p data && cd data
for y in 2023 2024 2025; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    curl -LO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$y-$m.zip
    curl -LO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$y-$m.zip.CHECKSUM
  done
done
sha256sum -c *.CHECKSUM
for z in *.zip; do unzip -oq "$z"; done
python3 - <<'EOF'
import csv, glob
rows = {}
for f in sorted(glob.glob("BTCUSDT-1h-*.csv")):
    for line in open(f):
        p = line.strip().split(",")
        if len(p) < 6 or not p[0].isdigit():
            continue
        ts = int(p[0])
        if ts > 10**14:
            ts //= 1000
        rows[ts] = p[1:6]
with open("btcusdt-1h-2023-2025.csv", "w", newline="") as fh:
    w = csv.writer(fh)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for t in sorted(rows):
        w.writerow([t] + rows[t])
print(len(rows), "bars")
EOF
cd ..

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file data/btcusdt-1h-2023-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jin0502-range-midpoint-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jin0502-range-midpoint-reclaim/backtest.json --output ./reports
```

`documents validate` reports `Range midpoint reclaim: valid
(0 warnings)`. The backtest writes
`reports/range-midpoint-reclaim-btcusdt-1h-2023-2025/result.json`;
its figures match the table above and the `result.json` in this
directory (run timestamps and elapsed time differ per run). Backtest
assumptions are in `backtest.json`: starting balance 100000 USDT,
cash account, fees custom maker 0.001 / taker 0.001 (0.1% per side),
`OhlcPath` bar execution, fill probability on limit 1, slippage
probability 0, fill-model seed 20261220, no parameter overrides.

## Files

`README.md` (this file), `strategy.json`, `backtest.json`,
`result.json` (engine result), `STRATEGY.md` (rationale and rejected
alternatives), `BACKTEST.md` (synthetic simulator detail),
`BENCHMARK.md`, `FIELD.md`, `ENTRY_ISSUE_DRAFT.md`, `ENTRY_NOTES.md`,
`indicator.json`, `indicator.cs`, `sim.py`, `results.json`
(synthetic), `DATA_SHA256SUMS`, `REPORT.md`, `MANIFEST.json`,
`SHA256SUMS`.

## AI-use disclosure

This strategy document, indicator and README were drafted with AI
assistance. Validation and backtest numbers were run for real and are
reproducible from the commands and seed given; synthetic data is
labelled synthetic wherever it is used.
