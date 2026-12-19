# Supertrend ADX Keltner Pullback

Long-only trend-pullback strategy for `BINANCE/ETHUSDT` spot on 1-hour candles, implemented as a version 2 BYTEX strategy document (`strategy.json`).

## Trading Idea

Many breakout strategies suffer from late entries during extended moves, while pure mean-reversion strategies bleed during directional sell-offs. This strategy combines three distinct roles:

1. **Trend regime filter:** `ind.supertrend` (`period=10`, `multiplier=3.0`) must have `direction > 0` (bullish) and `ind.adx` (`period=14`) must be `>= 20` to avoid flat, directionless chop.
2. **Pullback entry trigger:** `bars:close` crosses back above the `ind.keltner` middle line (`period=20`, `k=1.5`, `atrPeriod=14`), entering as short-term momentum resumes inside an existing uptrend.
3. **Multi-layer risk management:**
   - **Position sizing:** `25%` of free USDT balance per trade, capped at `5,000 USDT` notional (`onlyWhenFlat=true`).
   - **Protective exit (`risk.exit`):** initial stop at `2.0 * ATR(14)` below entry, profit target at `2.0R`, stop trailed to `breakeven + 0.1%` once the trade reaches `+1.0R`, and a `72`-bar (3-day) time stop.
   - **Structural exit (`act.close`):** immediate flat exit if Supertrend flips bearish (`direction < 0`).
   - **Account-level throttles:** `risk.cooldown` (`6` bars after any closed position) and `risk.dailyLoss` (`3.0%` of free balance realized loss cap per day).

## Market, Dataset, and Assumptions

- **Engine commit:** `a0e400c` (`.NET SDK 10.0.405`)
- **Instrument:** `bx-market:v2/BINANCE/ETHUSDT` (Binance Spot)
- **Candle series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider` (`1h` bars)
- **Historical window:** `2025-07-01T00:00:00Z` to `2025-12-31T23:00:00Z` (`4,416` hourly bars, immutable past window)
- **Starting balance:** `10,000 USDT` (`Cash` account, `Netting` OMS, `ohlcPath` bar execution, Binance default spot fees)
- **Source CSV SHA-256:** `266386430dcc5c194690b24c070d4da88a1b1af09542689362209b32eafacbda`

## Reproducing the Backtest

Run all commands from the repository root.

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cunyadasilva-supertrend-keltner-pullback/strategy.json
```

Expected output:

```text
Supertrend ADX Keltner Pullback: valid (0 warnings)
```

### 2. Fetch public Binance ETHUSDT 1h data and build the local catalog

No API key is required (uses public Binance spot REST klines):

```sh
python3 - <<'PY'
import csv, hashlib, json, pathlib, urllib.request
start_ms, end_ms = 1751328000000, 1767225600000
rows, cur = [], start_ms
while cur < end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=ETHUSDT&interval=1h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
    data = json.loads(urllib.request.urlopen(url, timeout=25).read())
    if not data:
        break
    rows.extend(data)
    cur = int(data[-1][0]) + 3600000
    if len(data) < 1000:
        break
out = pathlib.Path("./binance_ethusdt_1h_2025h2.csv")
with out.open("w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
print("bars:", len(rows), "sha256:", hashlib.sha256(out.read_bytes()).hexdigest())
PY

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./binance_ethusdt_1h_2025h2.csv \
  --kind bars \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms
```

Verify catalog validation against the strategy document:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cunyadasilva-supertrend-keltner-pullback/strategy.json \
  --catalog ./catalog
```

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cunyadasilva-supertrend-keltner-pullback/backtest.json \
  --output ./reports
```

The engine writes `./reports/cunyadasilva-supertrend-keltner-pullback/result.json`.

## Verified Results (`result.json`)

| Metric | Value | Units |
| --- | --- | --- |
| Iterations | `4,416` | 1h bars |
| Total orders | `90` | orders |
| Total / closed positions | `28` / `28` (`0` open) | positions |
| Winners / losers | `7` / `21` (`25.0%` win rate) | positions |
| Average winner / loser | `+109.18` / `-43.63` (`2.50x` payoff ratio) | USDT |
| Starting balance | `10,000.00` | USDT |
| Ending balance | `9,848.06` (`-1.52%`) | USDT |
| Realized PnL | `-151.94` | USDT |
| Total commissions | `140.46` | USDT |
| Maximum drawdown | `463.22` (`4.53%`) | USDT |
| Profit factor | `0.83` | ratio |
| Sharpe / Sortino | `-0.51` / `-0.74` | annualized |
| Faulted strategies | `0` (`[]`) | count |

Re-running the backtest reproduces every order, fill, balance, and equity-curve figure identically (only wall-clock timestamps and `elapsedSeconds` differ).
