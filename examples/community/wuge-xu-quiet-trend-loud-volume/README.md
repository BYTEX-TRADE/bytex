# Quiet Trend, Loud Volume

A long-only Bytex document strategy by **wuge-xu** for the Community Strategy track.

The idea is simple: only participate when the trend is already established, but do not chase. Wait for a quiet reset inside the uptrend, then require volume-backed momentum to return before buying.

## Entry: four gates, held for two bars

All four conditions must be true at the same time, and the combined setup must hold for **2 consecutive bars** (`cond.holdFor`) before a market buy is sent:

1. **Trend** — close is above EMA89 **and** EMA34 is above EMA89.
2. **Timing / reset** — RSI14 is inside a 42–62 mid band: reset from overbought, not yet broken down.
3. **Momentum repair** — CCI20 is back above 0.
4. **Volume confirmation** — MFI14 is above 55, so the move is backed by money flow, not just price.

## Position and exit

- Long only, entries only when flat (`onlyWhenFlat`).
- Sizing: `riskPercent` — risk **1% of equity** per trade.
- Stop level: the **20-bar swing low** (`level.range`, excluding the current bar). The same level feeds both the order's risk sizing (`buy:stop`) and the exit guard (`protect:stopLevel`), so the sized risk matches the actual stop.
- Target: **1.5R**.
- Trailing: after **+1R**, the stop moves to breakeven.
- Phases: `armed` → `inPosition` on `buy:filled`, back to `armed` on `protect:closed`.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `fastPeriod` | 34 | Fast EMA period |
| `slowPeriod` | 89 | Slow EMA period |
| `rsiPeriod` | 14 | RSI period |
| `rsiFloor` | 42 | RSI reset floor |
| `rsiCeiling` | 62 | RSI chase ceiling |
| `cciPeriod` | 20 | CCI period |
| `mfiPeriod` | 14 | MFI period |
| `mfiFloor` | 55 | MFI volume floor |
| `confirmBars` | 2 | Bars the setup must hold |
| `swingLookback` | 20 | Swing-low lookback for the stop |
| `riskPercent` | 1 | Risk per trade (% of equity) |

Instrument: `BTCUSDT` on Binance, 5-minute candles (`bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider`).

## Backtest evidence

Offline simulation only — no live orders were placed. The run was executed with the Bytex CLI on GitHub Actions (Ubuntu) against public Binance Vision spot klines.

- Data: BTCUSDT 5m, **2026-12-01 to 2026-12-22 UTC** (daily files from `data.binance.vision`; 6,048 bars)
- Starting balance: **10,000 USDT** (cash account)
- Config: [`backtest.json`](./backtest.json) · Full report: [`result.json`](./result.json)

| Metric | Value |
| --- | --- |
| Ending equity | 9,179.36 USDT |
| Total return | -8.21% |
| Trades | 40 |
| Win rate | 37.5% |
| Profit factor | 0.644 |
| Max drawdown | 9.58% |
| Sharpe ratio (engine report, USDT) | -5.59 |
| Commissions paid | 653.96 USDT |
| Time in market | 32.69% |

The strategy **lost 820.64 USDT** over the three weeks. The 40 closed positions lost 166.68 USDT before commissions. Fees account for the remaining 653.96 USDT. The maximum drawdown reached 9.58%. This single historical run gives no evidence of profitability.

### How to check the figures

Use the USDT row in `currencies` in [the report](./result.json). The 40 non-overlapping holding periods total 593,100 seconds. Dividing this by 6,048 five-minute bars (1,814,400 seconds) gives the time in market. The measure counts elapsed time and gives no extra weight to larger positions.

The engine recorded 80 fills (65 taker and 15 maker). Each commission is approximately 0.1% of quantity times price. The report shows a bar volume share of 0.10 with zero bounded fills. The configuration uses the engine defaults for execution.

## Reproduce

From the repository root (requires the .NET SDK pinned in `global.json`):

```bash
# 1. Download BTCUSDT 5m daily klines (2026-12-01 .. 2026-12-21) from Binance Vision
#    https://data.binance.vision/data/spot/daily/klines/BTCUSDT/5m/BTCUSDT-5m-YYYY-MM-DD.zip
#    and convert them to bars.csv with header: timestamp,open,high,low,close,volume
#    (timestamp = unix milliseconds)

CAT=examples/community/wuge-xu-quiet-trend-loud-volume/catalog

# 2. Register instruments and import the bars into a local catalog
#    (the Vision mirror avoids regional blocks on api.binance.com)
dotnet run --project src/Bytex.Cli -c Release -- catalog fetch-instruments \
  --path "$CAT" --venue BINANCE --quote USDT --base-url https://data-api.binance.vision

dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  --path "$CAT" --file bars.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider \
  --timestamp-format unix_ms

# 3. Run the offline backtest
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  -c examples/community/wuge-xu-quiet-trend-loud-volume/backtest.json \
  -o /tmp/bytex-out
```

`backtest.json` follows the structure of `examples/configs/backtest-document.json`: `data` is an array with `catalogPath` inside each element, and the strategy `documentPath` lives under `strategies[].payload`.

## Files

- [`strategy.json`](./strategy.json) — the Bytex document strategy (schema 2.0)
- [`backtest.json`](./backtest.json) — backtest configuration used for the evidence run
- [`result.json`](./result.json) — full engine report from that run (metrics, trades, equity curve)
- `README.md` — this file

## Disclaimer

Original work by wuge-xu for the Bytex hackathon Community Strategy track. Backtest and paper use only. Past simulated performance does not predict future results. This is not investment advice, and no real trading was performed.

## Reproduction record

- Evidence run (build, catalog import, backtest and result write all succeeded): https://github.com/wuge-xu/bytex/actions/runs/51226825286/job/158230183588
- Checked-out tree for that run: [`761e17cda479c258488b2b6623c8aacef7c61cf9`](https://github.com/wuge-xu/bytex/tree/761e17cda479c258488b2b6623c8aacef7c61cf9)
- Engine baseline commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`

Validate the strategy document first (official command from `examples/community/README.md`, directory adapted):

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/wuge-xu-quiet-trend-loud-volume/strategy.json
```

Fetch the exact input data and build `bars.csv` (the same acquisition/conversion commands used by the evidence run, copyable as-is):

```bash
python3 - <<'PY'
import csv, datetime, io, urllib.request, zipfile
rows = []
start = datetime.date(2026, 12, 1)
for i in range(21):
    day = start + datetime.timedelta(days=i)
    url = f"https://data.binance.vision/data/spot/daily/klines/BTCUSDT/5m/BTCUSDT-5m-{day.isoformat()}.zip"
    print("fetch", url, flush=True)
    data = urllib.request.urlopen(url).read()
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        name = z.namelist()[0]
        text = z.read(name).decode()
    for line in text.strip().splitlines():
        p = line.split(",")
        ts = int(p[0])
        if ts > 10_000_000_000_000:
            ts //= 1000
        rows.append([ts, p[1], p[2], p[3], p[4], p[5]])
rows.sort()
with open("bars.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print("bars", len(rows), rows[0], rows[-1])
PY
```

Then register instruments, import the bars and run the backtest with the catalog/backtest commands in the Reproduce section above.

Dataset check: the 21 Binance Vision daily archives (2026-12-01 through 2026-12-21) were independently re-downloaded and converted with the same timestamp conversion, sorting and Python `csv.writer` default CRLF line endings, regenerating `bars.csv` with 6,048 consecutive bars, 528,633 bytes, covering 2026-12-01 00:00 UTC to before 2026-12-22 00:00 UTC (last bar 2026-12-21 23:55 UTC); its first and last rows match the evidence run log. SHA-256 of that independently regenerated CSV: `941b5bad574f572fb97cec27ceb411165c54720c5c6499f86c8e992795095ba9`. Note this checksum is from the independent re-fetch with the same commands, not a checksum recorded by the original evidence run itself.
