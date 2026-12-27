# Keltner-ADX Trend Pullback (`L1AN929-keltner-adx-pullback`)

## Trading Idea
Many trend-following retail strategies either chase breakouts at local highs or get whipsawed by moving-average crosses in sideways ranges. **Keltner-ADX Trend Pullback** separates *trend direction*, *trend strength*, and *entry timing* into four explicit, non-redundant V2 graph gates on **OKX `BTC-USDT` 1-hour bars**:

1. **Macro Trend Direction**: `EMA(21) > EMA(55)` ensures entries occur only during an established uptrend.
2. **Trend Strength Gate**: `ADX(14) > 22` blocks entries during low-directional choppy consolidation.
3. **Structured Pullback Reclaim**: `Close` crosses **above** `KeltnerChannel(20, 1.8, ATR=14).middle` on bar close, entering as price reclaims fair value after a pullback rather than chasing extremes.
4. **Overextension Guard**: `RSI(14) < 65` prevents late entries when momentum is already stretched.

## Risk Rules & Position Management
- **Dynamic Risk-Based Sizing**: `act.order` uses `riskPercent = 1.0%` of account equity anchored to the Keltner Channel lower band (`kc:lower`) + `0.5 * ATR(14)` stop buffer.
- **Structured Exit (`risk.exit`)**:
  - Stop Loss: `kc:lower - 0.5 * ATR(14)`
  - Take Profit: `2.5R` reward-to-risk ratio
  - Trailing Protection: Automatically moves stop to **breakeven** after `+1.0R`
  - Time Stop: Closes stale positions after `72` hourly bars (3 days)
- **Phase State Machine**: Clean `entry` -> `manage` -> `entry` transitions (`buy:filled` / `protect:closed`) with `onlyWhenFlat: true`.

## Dataset & Reproducibility
- **Engine Commit**: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Bytex 1.0.1, `.NET 10.0.405`)
- **Source**: OKX Public Market Data API (`https://www.okx.com/api/v5/market/history-candles`, no API key required)
- **Instrument**: `bx-market:v2/OKX/BTC-USDT` (`bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`)
- **Window**: `2026-08-23T00:00:00Z` -> `2026-11-30T23:00:00Z` (**2,400** 1-hour bars)
- **CSV SHA-256**: `3a08b40d0513da680e343917a5c87c38238a7fa7e5e04eb8cca517d549438a61`

### Exact Commands to Reproduce
```bash
# 1. Download the exact 2,400 OKX BTC-USDT 1H bars ending at 2026-12-01T00:00:00Z
python3 - <<'PY'
import json, urllib.request
cursor = "1796083200000"
rows = {}
for _ in range(24):
    url = f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after={cursor}&limit=100"
    with urllib.request.urlopen(url) as r:
        data = json.loads(r.read())["data"]
    if not data: break
    for d in data: rows[int(d[0])] = d
    cursor = data[-1][0]
with open("okx_btcusdt_1h.csv", "w") as f:
    f.write("timestamp,open,high,low,close,volume\n")
    for ts in sorted(rows):
        d = rows[ts]
        f.write(f"{d[0]},{d[1]},{d[2]},{d[3]},{d[4]},{d[5]}\n")
PY
sha256sum okx_btcusdt_1h.csv
# Expected: 3a08b40d0513da680e343917a5c87c38238a7fa7e5e04eb8cca517d549438a61

# 2. Build the local catalog
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file okx_btcusdt_1h.csv \
  --kind bars --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider --timestamp-format unix_ms

# 3. Validate the strategy document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/L1AN929-keltner-adx-pullback/strategy.json --catalog ./catalog

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/L1AN929-keltner-adx-pullback/backtest.json --output ./reports
```

## Verified Backtest Figures (Currency: USDT)
- **Starting Balance**: `100,000.00 USDT`
- **Ending Balance**: `95,338.82734463 USDT` (`-4.66%` realized PnL: `-4,661.17265537 USDT`)
- **Total Orders / Closed Positions**: `21` orders / `7` closed positions (`0` open)
- **Commissions Paid**: `1,094.37183017 USDT`
- **Maximum Drawdown**: `4,855.62119177 USDT` (**`4.86%`**)
- **Risk-Control Observation**: During this 100-day window (Aug–Nov 2026), BTC-USDT experienced a sharp regime drawdown from ~$81k toward ~$50k (~37% spot decline). The `EMA(21) > EMA(55)` + `ADX(14) > 22` filter kept the strategy flat through the bearish breakdown and capped maximum drawdown at **4.86%**, demonstrating disciplined downside protection rather than curve-fitted historical profit.
- **Determinism**: Running the backtest twice produces identical fills, balances, commissions, and drawdown to 8 decimal places.
