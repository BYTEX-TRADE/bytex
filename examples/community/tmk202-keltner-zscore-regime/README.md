# Keltner Z-Score Regime Breakout (`tmk202-keltner-zscore-regime`)

An original Version 2 Bytex strategy document implementing a long-only volatility-expansion breakout on `BINANCE` spot `BTCUSDT` (4-hour candles) gated by a four-part regime filter and full bracket/time/account risk controls.

## Trading Idea

Standard channel breakouts suffer from two recurring failure modes on crypto spot markets: (1) false breakouts during macro downtrends, and (2) chasing parabolic exhaustion candles where risk-to-reward has already collapsed.

This strategy separates **trigger**, **regime**, and **risk** into explicit V2 graph nodes:

- **Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT` on 4H candles (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`).
- **Entry Trigger (`kcBreakout`):** Bar-close cross of `close` above the 20-bar Keltner Channel upper band (`period = 20`, `k = 1.75`, `atrPeriod = 14`).
- **Four-Part Regime Filter (`regimeOk`):**
  1. **Macro Trend (`trendUp`):** 6-bar percentage slope of `EMA(120)` (20-day macro baseline on 4H) is strictly positive (`> 0`).
  2. **Trend Strength (`adxStrong`):** `ADX(14) >= 20` filters out flat range chop.
  3. **Anti-Chase Cap (`zNotExtended`):** 20-bar `Z-Score(close) <= 2.8` blocks entries on already-exhausted parabolic spikes.
  4. **Volume-Weighted Momentum (`mfiConfirm`):** `MFI(14) > 52` confirms net buying pressure accompanies the breakout.
- **Account Guards:**
  - `risk.cooldown`: 3-bar post-close cooldown (`afterAnyClose = true`) to prevent immediate whipsaw re-entries.
  - `risk.dailyLoss`: 3.0% daily loss circuit breaker (`percentOfBalance`).
- **Position Sizing (`buy`):** `riskPercent` sizing risking `1.0%` of account equity per trade, sized against the Keltner lower band stop distance (`onlyWhenFlat = true`).
- **Exit Management (`protect`):**
  - **Initial Stop:** Anchored to `keltner:lower` minus `0.5 * ATR(14)`.
  - **Profit Target:** `3.0R` take-profit limit order.
  - **Trailing Stop:** Moves stop to breakeven (`0R`) once price reaches `+1.0R`.
  - **Time Stop:** Closes stagnant positions after `72` 4H bars (12 days).
- **Phase Machine:** Two phases (`entry` -> `manage` on `buy:filled`, `manage` -> `entry` on `protect:closed`) with `repeat.enabled = true`.

## Engine & Dataset

- **Bytex Engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Bytex Engine `1.0.1`, `.NET 10.0.405` on macOS ARM64)
- **Dataset:** 2,190 real Binance Spot `BTCUSDT` 4H candles covering one full year (`2025-12-01T00:00:00Z` through `2026-11-30T20:00:00Z`, `unix_ms` `1764547200000` to `1796068800000`), fetched from the public Binance Spot REST API (`GET https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h`, no API key or subscription required).
- **CSV SHA-256:** `b80c83b958979afd76ac1605b0a329567231ba868c9e34c2c56e51bf2f57ebd5`

## Reproduce the Run

Run all commands from the repository root (`bytex/`).

### 1. Download the 1-year Binance Spot `BTCUSDT` 4H CSV

```sh
python3 - << 'EOF'
import csv, json, urllib.request
from datetime import datetime, timezone

start_ms = int(datetime(2025, 12, 1, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
end_ms   = int(datetime(2026, 12, 1, 0, 0, tzinfo=timezone.utc).timestamp() * 1000) - 1

rows, cur = [], start_ms
while cur <= end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h&startTime={cur}&endTime={end_ms}&limit=1000"
    with urllib.request.urlopen(url, timeout=30) as resp:
        batch = json.loads(resp.read().decode())
    if not batch:
        break
    rows.extend(batch)
    cur = batch[-1][0] + 4 * 3600 * 1000

with open("./binance_btcusdt_4h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
print(f"Wrote {len(rows)} bars")
EOF
```

### 2. Populate the local Bytex Parquet catalog

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --venue BINANCE --quote USDT --catalog ./catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --file ./binance_btcusdt_4h.csv \
  --catalog ./catalog \
  --venue BINANCE \
  --symbol BTCUSDT \
  --interval 4h \
  --timestamp-format unix_ms
```

### 3. Validate the strategy document against the catalog

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tmk202-keltner-zscore-regime/strategy.json \
  --catalog ./catalog
```

Expected output:

```text
Keltner Z-Score Regime Breakout: valid (0 warnings)
```

### 4. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tmk202-keltner-zscore-regime/backtest.json \
  --output ./reports
```

The Engine writes `./reports/tmk202-keltner-zscore-regime-btcusdt-4h/result.json`.

## Reported Figures (`result.json`)

Backtest window: `2025-12-01T00:00:00Z` to `2026-11-30T20:00:00Z` (`2,190` 4H bars), `BINANCE` cash venue, starting balance `100,000.00 USDT`, default Binance Spot taker/maker fees.

| Metric | Value | Units |
| --- | --- | --- |
| Starting balance | `100,000.00` | USDT |
| Ending balance | `100,910.50071521` | USDT |
| Net realized PnL | `+910.50071521` (`+0.91%`) | USDT (%) |
| Total commissions | `499.50299079` | USDT |
| Maximum drawdown | `5,141.74609659` (`5.07%`) | USDT (%) |
| Total orders | `39` | orders |
| Closed positions (open) | `11` (`0` open, `0` faults) | positions |
| Win rate (W / L) | `45.5%` (`5` winners / `6` losers) | % (count) |
| Profit factor | `1.19` | ratio |
| Expectancy | `+82.77` | USDT / trade |
| Sharpe / Sortino | `0.18` / `0.35` | ratio |
| Average trade duration | `8d 04:00:00` (`705,600` s) | time |

### Determinism Verification

Running the identical backtest command twice produces byte-identical canonical results (excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`):

- Canonical `result.json` SHA-256 (Run 1 & Run 2): `df530a60200f5cc75f369c5d49d5525d0d408b896bce95d1f7246a7a035e8844`
