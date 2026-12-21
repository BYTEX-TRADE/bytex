# ADX-Gated Keltner Pullback (`khanglvm-keltner-adx-regime`)

## Trading idea

Trend-following strategies often get whipsawed during range-bound markets, while naive mean-reversion entries buy into falling knives. This version 2 strategy document pairs **regime confirmation** with **pullback execution** and layered account-level risk controls:

- **Market & timeframe:** Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`), 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`).
- **Entry conditions (all must hold on bar close while flat):**
  1. `close` crosses back above the 20-bar Keltner Channel lower band (`ind.keltner`, `k = 1.5`, `atrPeriod = 14`), signaling that a pullback has stabilized.
  2. `close` remains above the 50-bar trend anchor EMA (`ind.ema`, `period = 50`).
  3. `ADX(14) > 20` (`ind.adx`), filtering out low-conviction sideways chop.
  4. `RSI(14) < 58` (`ind.rsi`), preventing entries into overextended spikes.
  5. Both `risk.cooldown` (6 bars after any closed position) and `risk.dailyLoss` (2.5% daily realized loss cap) report `ok`.
- **Position sizing & exit rules:**
  - Risk-percent sizing (`riskPercent = 1.0%` of equity) anchored to the Keltner lower band and `ATR(14)`.
  - Initial stop at `2.0 × ATR(14)` below entry, profit target at `2.5R`, trailing stop moved to breakeven after `1.0R`, and a `48`-bar time stop to release stagnant capital.

## Reported figures (reproducible check)

Verified on Engine commit `9a6856b` (`.NET 10.0.405`, macOS arm64) over **4,392 real Binance Spot `BTCUSDT` 1h bars** (`2026-06-01T00:00:00Z` to `2026-11-30T23:00:00Z`, starting cash `100,000.00 USDT`, real Binance Spot fee tiers):

| Metric | Value |
| --- | --- |
| Document validation (`--catalog`) | `valid (0 warnings)` |
| Iterations (1h bars) | `4,392` |
| Total orders / fills | `15` orders / `10` fills |
| Closed positions (open / faulted) | `5` closed (`0` open, `0` faulted) |
| Win rate (winners / losers) | `60.0%` (`3` winners / `2` losers) |
| Average winner / average loser | `+2,458.55 USDT` / `-723.12 USDT` |
| Total commissions | `984.76892849 USDT` |
| Ending equity | **`105,929.40930701 USDT`** (`+5.93%` net) |
| Maximum drawdown | **`1,481.28895440 USDT` (`1.46%`)** |

Rerunning the exact backtest twice produces identical fills, positions, and ending balances (`result.json`).

## Reproduce the run

Run all commands from the repository root:

1. **Fetch the exact public Binance `BTCUSDT` 1h dataset** (`2026-06-01T00:00:00Z` to `2026-12-01T00:00:00Z`, expected `4,392` rows, SHA-256 `36abfb6d051c8b80c3be84c527aef178c434817af56c0f7d55cc9c63405b44bf`):

   ```sh
   python3 - <<'PY'
   import urllib.request, json, hashlib, csv, time
   start_ms, end_ms = 1780272000000, 1796083200000
   rows, cur = [], start_ms
   while cur < end_ms:
       url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={cur}&endTime={end_ms-1}&limit=1000"
       with urllib.request.urlopen(url, timeout=20) as r:
           batch = json.loads(r.read())
       if not batch:
           break
       rows.extend(batch)
       cur = batch[-1][0] + 3600000
       if len(batch) < 1000:
           break
       time.sleep(0.15)
   with open("btcusdt_1h_20260601_20261201.csv", "w", newline="") as f:
       w = csv.writer(f)
       w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
       for k in rows:
           w.writerow([k[0], k[1], k[2], k[3], k[4], k[5]])
   print("rows:", len(rows), "sha256:", hashlib.sha256(open("btcusdt_1h_20260601_20261201.csv", "rb").read()).hexdigest())
   PY
   ```

2. **Populate the local catalog and validate the strategy document:**

   ```sh
   dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
   dotnet run --project src/Bytex.Cli -- catalog import-csv \
     --path ./catalog \
     --file btcusdt_1h_20260601_20261201.csv \
     --kind bars \
     --instrument bx-market:v2/BINANCE/BTCUSDT \
     --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
     --timestamp-format unix_ms
   dotnet run --project src/Bytex.Cli -- documents validate \
     --document examples/community/khanglvm-keltner-adx-regime/strategy.json \
     --catalog ./catalog
   ```

3. **Run the backtest:**

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest \
     --config examples/community/khanglvm-keltner-adx-regime/backtest.json \
     --output ./reports
   ```

   Compare `./reports/khanglvm-keltner-adx-regime-btcusdt-1h/result.json` with `examples/community/khanglvm-keltner-adx-regime/result.json`.
