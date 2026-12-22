# Keltner + ADX + RSI Trend Pullback (`ETHUSDT` `4h` Spot)

An original version 2 JSON strategy document for **BYTEX Engine `v1.0.1`** (`1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`). No C# code is required.

## Trading Idea

This is a **long-only spot trend-pullback** strategy on `BINANCE` `ETHUSDT` `4h` bars:

1. **Regime & direction filter (`ind.adx`):** Require an active bullish trend with `ADX(14) > 20` and `+DI > -DI`.
2. **Pullback zone entry (`ind.keltner`, `ind.rsi`):** Require price to sit inside the lower Keltner pullback zone (**`kc:lower <= close <= kc:middle`**) while `RSI(14) < 48` — avoiding entries during waterfall breakdowns below the lower Keltner band.
3. **Risk gates (`risk.dailyLoss`, `risk.cooldown`):**
   - Stop opening new trades once daily realized loss reaches **2%** of free quote balance (`percentOfBalance`).
   - Enforce a **6-bar (24h) cooldown** after any closed position.
4. **Position sizing (`act.order`):** Market buy sized at **25%** of free `USDT` balance (`onlyWhenFlat: true`).
5. **Protective exits (`risk.exit`):**
   - Stop-loss: **2.0 × ATR(`atrPeriod`)** below entry price.
   - Take-profit: **2.5 R**.
   - Trailing stop: Move stop to **breakeven** once the trade reaches **+1.2 R**.
   - Time stop: Close after **42 bars (7 days)** if neither stop nor target has hit.

## Parameters

| Parameter | Type | Default | Meaning |
| --- | --- | ---: | --- |
| `keltnerPeriod` | `int` | `20` | Keltner Channel EMA midline period (bars) |
| `keltnerMult` | `decimal` | `1.5` | Keltner Channel ATR multiplier (`kc:lower` band floor) |
| `atrPeriod` | `int` | `14` | Shared ATR period used by both `ind.keltner` and `ind.atr` |
| `adxPeriod` | `int` | `14` | ADX lookback period (bars) |
| `adxMin` | `decimal` | `20` | Minimum ADX trend strength |
| `rsiPeriod` | `int` | `14` | RSI lookback period (bars) |
| `rsiPullback` | `decimal` | `48` | RSI ceiling for pullback entries |
| `stopAtrMult` | `decimal` | `2` | Initial stop distance in ATR multiples |
| `targetR` | `decimal` | `2.5` | Take-profit target in R multiples |
| `trailAfterR` | `decimal` | `1.2` | Profit threshold (R) to trail stop to breakeven |
| `balancePct` | `decimal` | `25` | Position size (% of free `USDT` balance) |
| `dailyLossPct` | `decimal` | `2` | Daily realized loss cap (% of free `USDT` balance) |
| `cooldownBars` | `int` | `6` | Bars to wait after any close before re-entering |
| `timeStopBars` | `int` | `42` | Maximum bars to hold an open position |

## Market Data & Provenance

- **Engine Release:** `v1.0.1` (`1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, rebased cleanly onto `origin/main` `0cc833d`)
- **Venue / Instrument:** `BINANCE` / `ETHUSDT` spot (`bx-market:v2/BINANCE/ETHUSDT`)
- **Candle Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider` (`4h` bars)
- **Window:** `2025-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (**2,190** bars)
- **Source:** Binance official market-data-only REST endpoint (`GET https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=4h`, fallback `https://api.binance.com/api/v3/klines`; no API key required)
- **Imported CSV SHA-256:** `20A7D119AA83A0BDACC10A5A8F0355AF827420645F647E9648C74D6F56BF62DF`

## Reproduce From a Fresh Checkout

### 1. Download the 2025 `ETHUSDT` `4h` CSV

Using `data-api.binance.vision` avoids regional HTTP 451 blocks (`api.binance.com` can be used as fallback if preferred).

**Bash / macOS / Linux (`curl` + `python3`):**

```bash
python3 - <<'EOF'
import hashlib, json, urllib.request
from datetime import datetime, timezone

start_ms = int(datetime(2025, 1, 1, 0, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
end_ms = int(datetime(2025, 12, 31, 23, 59, 59, tzinfo=timezone.utc).timestamp() * 1000)
cursor = start_ms
rows = ["timestamp,open,high,low,close,volume"]

while cursor <= end_ms:
    url = f"https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=4h&startTime={cursor}&endTime={end_ms}&limit=1000"
    with urllib.request.urlopen(url, timeout=30) as resp:
        batch = json.loads(resp.read().decode("utf-8"))
    if not batch:
        break
    for k in batch:
        ts = int(k[0])
        rows.append(f"{ts},{k[1]},{k[2]},{k[3]},{k[4]},{k[5]}")
        cursor = ts + 1
    if len(batch) < 1000:
        break

data = ("\n".join(rows) + "\n").encode("utf-8")
with open("ethusdt-4h-2025.csv", "wb") as f:
    f.write(data)
print("rows:", len(rows) - 1, "sha256:", hashlib.sha256(data).hexdigest().upper())
EOF
```

**PowerShell (Windows):**

```powershell
$startMs = [DateTimeOffset]::Parse("2025-01-01T00:00:00Z").ToUnixTimeMilliseconds()
$endMs = [DateTimeOffset]::Parse("2025-12-31T23:59:59Z").ToUnixTimeMilliseconds()
$cursor = $startMs
$rows = New-Object System.Collections.Generic.List[string]
$rows.Add("timestamp,open,high,low,close,volume")
while ($cursor -le $endMs) {
  $url = "https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=4h&startTime=$cursor&endTime=$endMs&limit=1000"
  $batch = Invoke-RestMethod -Uri $url -TimeoutSec 30
  if ($null -eq $batch -or $batch.Count -eq 0) { break }
  foreach ($k in $batch) {
    $ts = [long]$k[0]
    $rows.Add("$ts,$($k[1]),$($k[2]),$($k[3]),$($k[4]),$($k[5])")
    $cursor = $ts + 1
  }
  if ($batch.Count -lt 1000) { break }
}
[System.IO.File]::WriteAllText("ethusdt-4h-2025.csv", (($rows -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
(Get-FileHash "ethusdt-4h-2025.csv" -Algorithm SHA256).Hash
```

### 2. Populate `./catalog`, Validate, and Run

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ethusdt-4h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/nadir-belarbi-keltner-adx-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/nadir-belarbi-keltner-adx-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/nadir-belarbi-keltner-adx-pullback/backtest.json
```

Both `documents validate` calls exit `0` with `valid (0 warnings)`. `backtest.json` writes output to `./reports/nadir-belarbi-keltner-adx-pullback/result.json`.

## Backtest Results (`result.json`)

Backtest period: `2025-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (`2,190` `4h` bars, `Cash` account, starting balance `100,000.00 USDT`).

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations | `2,190` | bars |
| Total Orders | `23` | orders |
| Total Positions | `7` (`7` closed, `0` open) | positions |
| Winners / Losers | `3` / `4` | positions |
| Win Rate | `42.86%` | % |
| Starting Balance | `100,000.00` | `USDT` |
| Ending Balance | `97,511.08396578` | `USDT` |
| Realized / Total PnL | `-2,488.91603422` (`-2.49%`) | `USDT` |
| Total Commissions | `349.67246522` | `USDT` |
| Max Drawdown | `4,230.46851581` (`4.17%`) | `USDT` |
| Sharpe / Sortino Ratio | `-0.65` / `-0.80` | ratio |
| Profit Factor | `0.46` | ratio |
| Expectancy | `-355.56` | `USDT` / trade |

### Notes & Limitations

- The strategy produced a **net loss (`-2.49%`)** over 2025 `ETHUSDT` `4h` spot data: 7 trades met the combined `ADX > 20`, `+DI > -DI`, `kc:lower <= close <= kc:middle`, and `RSI < 48` filter, and the 4 losers (`-1,159.40 USDT` avg) outweighed the 3 winners (`+716.23 USDT` avg). Reported transparently without curve-fitting.
- **Determinism:** Two independent runs from scratch produced identical `result.json` output across all trading, balance, equity-curve, and statistic fields; only the three wall-clock metadata fields (`runStarted`, `runFinished`, `elapsedSeconds`) differed (`0.804s` vs `0.767s`).
