# Intraday VWAP Band Regime Pullback with Scale-Out (`crypto-mma-vwap-regime-scaleout`)

A two-phase BYTEX v2 strategy document for Binance Spot `BTCUSDT` on **15-minute candles** (96 bars per UTC day).

## Trading idea

Daily VWAP resets at `00:00 UTC`. On 15-minute bars (`level.vwapBands`), intraday pullbacks into the lower VWAP value zone (`[lower band, VWAP]`) inside an established upward regime provide defined-risk continuation entries without chasing breakouts.

1. **Market & timeframe:** `bx-market:v2/BINANCE/BTCUSDT` (spot), 15-minute provider bars (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`).
2. **Entry conditions (`scan` phase):**
   - Macro trend alignment: `close > EMA(96)` (24-hour exponential moving average).
   - Directional trend strength: `ADX(14) >= 18` and `+DI > -DI`.
   - Intraday value pullback confirmation: `close` stays inside `[vwapBands.lower, vwapBands.vwap]` (`k = 1.0`, 48-bar deviation window) for `2` consecutive closed 15m bars (`cond.holdFor`).
   - Account-level risk gates: daily realized loss below `2.0%` of free balance (`risk.dailyLoss`) and `8`-bar (2-hour) post-loss cooldown (`risk.cooldown`).
3. **Position sizing:** `riskPercent = 1.0%` against the lower VWAP band stop anchor, capped by `maxPercentOfBalance = 25%` so narrow stops never over-allocate the account.
4. **Exit and position management (`manage` phase, entered on `buy:filled`):**
   - Protective exit (`risk.exit`): stop anchored at `vwapBands.lower - 1.5 * ATR(14)`, final target at `+2.5R`, breakeven trail armed after `+1.0R`, and a `48`-bar (12-hour) time stop.
   - Partial profit taking (`act.scaleOut` + `cond.once`): trims `40%` of the position once `rMultiple >= 1.2` while the remaining `60%` runs under the resized protective stop/target.
   - Transitions back to `scan` on `protect:closed`.

## Dataset and checksums

- **Engine commit:** `a0e400c` (`.NET 10.0.405`)
- **Source:** Official Binance Vision public spot monthly kline archives (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/`)
- **Period:** `2025-09-01T00:00:00Z` to `2025-11-30T23:45:00Z` (**91 days, 8,736 bars**)
- **SHA-256 verification:**

| File | SHA-256 |
|---|---|
| `BTCUSDT-15m-2025-09.zip` | `b8c6bddf326809830bc5e21043222850699890ea0947d13d1fb98e13339191ca` |
| `BTCUSDT-15m-2025-10.zip` | `e70fe6171cc61d01a915c7c7c22f325723c1d7d5216223472ed487f72d693524` |
| `BTCUSDT-15m-2025-11.zip` | `23040caa8960c13e0a4875504bb6042396b9fee5eef2ea08e12c5249f51d61df` |
| Combined CSV (`8,736` rows) | `95d1aadf3f4fd3cf540198c9693158576a42323e86157c4d9f857a8b8a4e53ad` |

## Reproduce the run

From the repository root:

```sh
# 1. Validate the strategy document (same check as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/crypto-mma-vwap-regime-scaleout/strategy.json

# 2. Download the three monthly archives from Binance Vision and combine CSVs
mkdir -p ./data
for m in 2025-09 2025-10 2025-11; do
  curl -sSL -o "./data/BTCUSDT-15m-${m}.zip" \
    "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-${m}.zip"
  unzip -o -q "./data/BTCUSDT-15m-${m}.zip" -d ./data
done
cat ./data/BTCUSDT-15m-2025-09.csv ./data/BTCUSDT-15m-2025-10.csv ./data/BTCUSDT-15m-2025-11.csv \
  > ./data/BTCUSDT-15m-2025-09-to-11.csv
shasum -a 256 ./data/BTCUSDT-15m-2025-09-to-11.csv

# 3. Populate local Parquet catalog (Binance Vision 2025 spot klines use unix_us timestamps)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./data/BTCUSDT-15m-2025-09-to-11.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_us \
  --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/crypto-mma-vwap-regime-scaleout/backtest.json \
  --output ./reports
```

The engine writes `./reports/crypto-mma-vwap-regime-scaleout/result.json`.

## Reported figures (check against `result.json`)

- **Venue assumptions:** Binance Spot cash account, starting balance `100,000.00 USDT`, `barExecution: "ohlcPath"`, instrument default fees (`0.10%` maker/taker).
- **Bars processed (`iterations`):** `8,736` (`2025-09-01T00:00:00Z` to `2025-11-30T23:45:00Z`)
- **Orders (`totalOrders`):** `102`
- **Fills (`fills.length`):** `65`
- **Closed positions (`trades.closedPositions`):** `28` (`0` open; `13` winners, `15` losers, win rate `46.43%`)
- **Final USDT balance (`currencies[0].endingBalance`):** `99,153.61 USDT` (`99153.6069493 USDT`)
- **Net realized PnL (`currencies[0].totalPnl`):** `-846.39 USDT` (`-0.85%`)
- **Total commissions (`currencies[0].totalCommissions`):** `1,391.82 USDT` (gross pre-fee PnL: `+545.43 USDT`)
- **Maximum drawdown (`currencies[0].maxDrawdown`):** `1,464.95 USDT` (`1.46%`)
- **Profit factor / Sharpe / Sortino:** `0.71` / `-1.27` / `-1.59`
- **Average position duration:** `6h 51m 58s` (`24,717.86` seconds)

### Honest assessment of the run

Across `2025-09-01` to `2025-11-30`, spot `BTCUSDT` declined from `108,246.36 USDT` into the low `90,000 USDT` range. The long-only strategy produced `+545.43 USDT` gross PnL before commissions while capping maximum drawdown at `1.46%`, but Binance's default `0.10%` spot taker fee (`1,391.82 USDT` across 65 fills) turned net PnL slightly negative (`-0.85%`). On lower-fee tiers or maker limit entries, the same structure clears fee drag; keeping the unadjusted default Binance spot fee schedule preserves realism and avoids curve-fitting.
