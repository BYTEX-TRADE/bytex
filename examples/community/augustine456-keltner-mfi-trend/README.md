# Keltner-MFI Trend Pullback (`augustine456-keltner-mfi-trend`)

An original JSON v2 strategy document for **BTCUSDT 4h spot** on Binance that enters volume-exhausted pullbacks inside confirmed uptrends while sitting flat through sustained downtrends.

## Trading Idea

Many spot trend strategies buy breakouts near local highs and suffer immediate mean-reversion stops, while pure mean-reversion strategies catch falling knives during bear regimes. This strategy separates **regime qualification** from **entry timing**:

1. **Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT`, 4-hour candles (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`).
2. **Entry Conditions (`cond.all`, all 4 must hold on bar close, flat only):**
   - **Macro trend filter:** `close > EMA(50)`
   - **Trend strength filter:** `ADX(14) > 20` (avoids sideways chop)
   - **Pullback location:** `close < KeltnerChannel(20, 1.5, 10).middle`
   - **Volume-weighted dip confirmation:** `MFI(14) < 45`
3. **Position Sizing & Risk Rules:**
   - Fixed spot order size: `0.1 BTC` market buy (`onlyWhenFlat: true`).
   - Stop-loss: `2.5%` below entry (`risk.exit`).
   - Profit target: `2.0R` (`5.0%` above entry).
   - Trailing stop: moves stop to **breakeven + 0.2% lock-in** once price reaches `1.0R` in profit.
   - Time stop: closes stagnant positions after `24` bars (4 days).

## Reported Backtest Figures (`result.json`)

- **Engine commit:** `0cc833d`
- **Dataset:** 1,000 real Binance Spot 4h `BTCUSDT` candles (`2026-07-14T12:00:00Z` to `2026-12-28T00:00:00Z`), CSV SHA-256: `c872198151140c9fffb817935eeb8af213960ca295847cbcbb9f6a0889bdfaba`
- **Starting Balance:** `100,000.00 USDT` (`0 BTC`), cash account, default Binance spot fees
- **Total Orders / Positions:** `13` orders, `4` positions (`3` closed, `1` open at period end)
- **Realized PnL:** `+46.378487 USDT` (`totalPnl: +4.100487 USDT`, `commissions: 53.052513 USDT`)
- **Ending Balances:** `95,144.416487 USDT` + `0.10 BTC`
- **Max Drawdown:** `291.158541 USDT` (`0.29%`)
- **Profit Factor:** `1.16` · **Expectancy:** `+17.09 USDT`

## Reproduce the Run

Run from the repository root:

```sh
# 1. Fetch the exact 1,000 Binance 4h BTCUSDT bars ending 2026-12-28T00:00:00Z (unix_ms=1798416000000)
python3 -c '
import csv, json, urllib.request
url = "https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h&limit=1000&endTime=1798416000000"
rows = json.loads(urllib.request.urlopen(url, timeout=15).read().decode())
with open("/tmp/binance_btcusdt_4h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
'

# 2. Populate ./catalog with Binance USDT spot instruments and the 4h BTCUSDT bars
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv   --path ./catalog   --file /tmp/binance_btcusdt_4h.csv   --kind bars   --instrument bx-market:v2/BINANCE/BTCUSDT   --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider   --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate   --document examples/community/augustine456-keltner-mfi-trend/strategy.json   --catalog ./catalog

# 4. Run the reproducible backtest
dotnet run --project src/Bytex.Cli -- backtest   --config examples/community/augustine456-keltner-mfi-trend/backtest.json   --output ./reports
```
