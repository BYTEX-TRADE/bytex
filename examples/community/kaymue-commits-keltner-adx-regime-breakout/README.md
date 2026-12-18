# Keltner-ADX Regime Breakout (OKX BTC-USDT 1H)

## Trading Idea

Breakout strategies in crypto spot markets suffer heavily from whipsaws during low-directional range regimes. This strategy combines a **Keltner Channel upper-band breakout** with two independent regime filters and two portfolio-level risk guards, expressed entirely as a Bytex v2 strategy document (`strategy.json`):

- **Market & Timeframe:** `bx-market:v2/OKX/BTC-USDT`, 1-hour bars (`bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`).
- **Entry conditions (`cond.all`, evaluated on `barClose`):**
  1. `bars:close` crosses above the Keltner Channel upper band (`ind.keltner`: EMA 20, ATR 14, multiplier `k = 1.8`).
  2. Trend-strength regime filter: `ind.adx(14) > 22`.
  3. Structural direction filter: `bars:close > ind.hma(30)`.
  4. Portfolio risk gates: `risk.cooldown` (6 bars after any losing trade) and `risk.dailyLoss` (2,500 USDT daily loss circuit breaker on 100,000 USDT starting equity = 2.5%).
- **Position sizing:** `act.order` long-only market order with `sizing.mode = riskPercent` (`1.0%` of equity risked per trade), anchored to the Keltner midline (`kc:middle`) and `ATR(14)`.
- **Exit & risk management (`risk.exit`):**
  - Initial protective stop at `kc:middle - 1.5 * ATR(14)`.
  - Take-profit target at `2.5R`.
  - Trailing stop moves to breakeven (`0R`) after price reaches `+1.0R`.
  - Two-phase state machine (`entry` -> `manage` on `buy:filled`, `manage` -> `entry` on `protect:closed`).

## Dataset & Reproduction

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Source:** OKX public REST API (`/api/v5/market/history-candles`, no API key required).
- **Window:** `2026-10-01T00:00:00Z` to `2026-12-15T00:00:00Z` (1,800 hourly bars).
- **CSV SHA-256 (`okx-btcusdt-1h.csv`):** `105775bbd9de4de2d2602843c539a6c9a15c0bb9c29bc51d6e33626303697fba`

### 1. Download the exact OKX 1H dataset

```bash
python3 - <<'PY'
import urllib.request, json, time, csv, hashlib
start_ms, end_ms = 1790812800000, 1797292800000
rows, after = {}, str(end_ms)
for _ in range(30):
    url = f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after={after}&limit=100"
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "bytex-repro"}), timeout=15) as r:
        batch = json.loads(r.read().decode()).get("data", [])
    if not batch: break
    for item in batch:
        ts = int(item[0])
        if start_ms <= ts < end_ms:
            rows[ts] = (ts, item[1], item[2], item[3], item[4], item[5])
    oldest = min(int(x[0]) for x in batch)
    if oldest <= start_ms: break
    after = str(oldest); time.sleep(0.12)
with open("okx-btcusdt-1h.csv", "w", newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for k in sorted(rows): w.writerow(rows[k])
print("rows:", len(rows), "sha256:", hashlib.sha256(open("okx-btcusdt-1h.csv","rb").read()).hexdigest())
PY
```

### 2. Populate the Parquet catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx-btcusdt-1h.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms
```

### 3. Validate the strategy document and run the backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kaymue-commits-keltner-adx-regime-breakout/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kaymue-commits-keltner-adx-regime-breakout/backtest.json \
  --output ./reports
```

## Reported Figures (`result.json`, currency: USDT)

Re-running the backtest twice produced bit-for-bit identical orders, fills, positions, and equity curves (only wall-clock `runStarted`/`runFinished`/`elapsedSeconds` differed):

| Metric | Value |
| --- | --- |
| Starting balance | `100,000.00 USDT` |
| Ending balance | `91,513.16090996 USDT` |
| Realized PnL | `-8,486.83909004 USDT` (`-8.49%`) |
| Total commissions | `1,005.75265503 USDT` |
| Maximum drawdown | `9,339.88322961 USDT` (`9.26%`) |
| Total orders / fills | `21` orders / `14` fills |
| Closed positions | `7` (long-only, `0` open at end) |
| Sharpe / Sortino ratio | `-2.90` / `-3.31` |
| Faulted strategies | `0` |

**Honest regime note:** Across this unoptimized Q4 2026 BTC-USDT window, spot BTC experienced repeated failed upside breakouts and choppy pullbacks; all 7 long-only breakout entries stopped out before reaching the 2.5R target, while `riskPercent` sizing (1% per trade), the 6-bar post-loss cooldown, and the daily-loss guard kept total drawdown bounded at `9.26%`. No post-hoc parameter tuning was performed to curve-fit this window.