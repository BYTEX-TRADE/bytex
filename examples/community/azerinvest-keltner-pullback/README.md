# Trend-Filtered Keltner Pullback (`azerinvest-keltner-pullback`)

**Author:** Rahman Huseynov (`@AZERINVEST`)  
**Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`  
**Format:** BYTEX Strategy Document Schema `2.0` (`strategy.json`, zero custom code)

---

## Trading Idea

A long-only spot trend-pullback strategy for **Binance `BTCUSDT` (`1h` bars)**. Instead of chasing breakouts, it waits for temporary pullbacks inside a confirmed macro uptrend and enters on lower-band reclamation while protecting capital with ATR-anchored stops, breakeven trailing, cooldowns, and a daily loss cap.

### Market & Timeframe
- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT` (Cash Spot account, `100,000 USDT` starting balance)
- **Candle series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (`1h` bars, evaluated on `barClose`)

### Entry Conditions (`entry` phase — all must hold on bar close)
1. **Macro uptrend:** `close > EMA(200)`
2. **Active trend regime:** `ADX(14) > 20`
3. **Pullback reclamation:** `close` crosses **above** `Keltner(20, 1.5, ATR 14).lower`
4. **Momentum headroom:** `RSI(14) < 55`
5. **Risk gates:** `6`-bar cooldown after any close (`risk.cooldown`) and `2,500 USDT` (`2.5%`) daily loss guard (`risk.dailyLoss`)

### Position Sizing & Exit Rules (`manage` phase)
- **Sizing:** `riskPercent = 1%` of balance measured against `keltner:lower`, capped at `maxPercentOfBalance = 25%` (`onlyWhenFlat: true`).
- **Stop loss:** `1.0 × ATR(14)` below `keltner:lower` (`anchor: "level"`).
- **Take profit:** `2.5R` target.
- **Breakeven trail:** moves stop to breakeven (`0R`) once unrealized profit reaches `1.0R`.
- **Time stop:** exits after `96` bars (`4` days) if neither stop nor target triggers.

---

## Backtest Results (Binance `BTCUSDT` 1h, Full Year 2025)

| Metric | Value | Units |
| --- | --- | --- |
| Period | `2025-01-01T00:00:00Z` → `2025-12-31T23:00:00Z` | `8,760` 1h bars |
| Total orders / fills | `108` orders / `72` fills | count |
| Closed positions (open at end) | `36` (`0` open) | count |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `100,683.51` | `USDT` |
| Net realized PnL | `+683.51` (`+0.68%`) | `USDT` |
| Total commissions paid | `1,827.39` | `USDT` |
| Maximum drawdown | `3,292.96` (`3.17%`) | `USDT` |
| Win rate / Profit factor | `27.8%` (`10W / 26L`) / `1.13` | ratio |
| Expectancy / Sharpe / Sortino | `+18.99 USDT` / `0.22` / `0.40` | per trade / ratio |

**Honest caveats:**
- Parameters are textbook defaults (`EMA 200`, `Keltner 20 / 1.5`, `ADX 20`, `RSI 55`, `2.5R`) — not sweep-fitted to 2025.
- Default Binance Spot taker/maker fee rates (`1,827.39 USDT` total commissions across `72` fills) absorb most gross edge (`~2.5K USDT` gross vs `+683.51 USDT` net); lower VIP fee tiers or limit entries would materially change net return.
- Spot-only long bias sits flat during extended sub-`EMA(200)` bear regimes.

---

## Reproduce the Run

Run all commands from the repository root.

### 1. Fetch the 2025 Binance `BTCUSDT` 1h dataset (public API, no key required)

```sh
mkdir -p /tmp/bytex-keltner
python3 -c '
import urllib.request, json, csv, hashlib
start_ms, end_ms, rows = 1735689600000, 1767225600000, []
cur = start_ms
while cur < end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
    with urllib.request.urlopen(url, timeout=15) as r:
        batch = json.loads(r.read().decode())
    if not batch: break
    rows.extend((k[0], k[1], k[2], k[3], k[4], k[5]) for k in batch)
    cur = batch[-1][0] + 3600000
    if len(batch) < 1000: break
p = "/tmp/bytex-keltner/btcusdt-1h-2025.csv"
with open(p, "w", newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"]); w.writerows(rows)
print(len(rows), hashlib.sha256(open(p,"rb").read()).hexdigest())
'
```

Expected output: `8760` bars with SHA-256 `bd46232e5e683219230c697615baef59c18f34089ddba5a2bc34da47eb07e1bb`.

### 2. Populate the local Parquet catalog

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-keltner --venue BINANCE --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-keltner \
  --file /tmp/bytex-keltner/btcusdt-1h-2025.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
```

### 3. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/azerinvest-keltner-pullback/strategy.json \
  --catalog ./catalog-keltner
```

Expected: `Trend-Filtered Keltner Pullback: valid (0 warnings)`.

### 4. Run the deterministic backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/azerinvest-keltner-pullback/backtest.json \
  --output ./reports-keltner
```

Re-running produces identical fills (`72`), positions (`36`), ending balance (`100,683.51 USDT`), and max drawdown (`3,292.96 USDT`) matching `result.json`.
