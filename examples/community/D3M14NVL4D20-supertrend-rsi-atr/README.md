# Macro Supertrend + EMA200 Regime with RSI Pullback & ATR Risk Exit

**Author:** `D3M14NVL4D20`  
**Format:** Bytex Strategy Document `schemaVersion: "2.0"` (`strategy.json`)  
**Market & Timeframe:** `bx-market:v2/BINANCE/BTCUSDT` · 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)

## Trading Thesis

Chasing momentum breakouts on 1-hour spot crypto bars suffers heavily from mean-reversion pullbacks and round-trip taker fees, whereas buying indiscriminate RSI dips gets caught in sustained bear trends. This strategy isolates **oversold pullbacks inside confirmed macro uptrends**:

1. **Dual Macro Regime Filter (1h bars):**
   - Bar close must sit above the 200-hour exponential moving average (`ind.ema(period=200)` — roughly 8.3 days of trend structure).
   - A wide 48-hour Supertrend (`ind.supertrend(period=48, multiplier=5.0)`) must be in a bullish state (`direction > 0`).
2. **Pullback Entry Trigger (`entry` phase):**
   - While flat and inside the bullish macro regime, waits for short-term exhaustion where 14-hour RSI dips to or below `39` (`ind.rsi(period=14) <= 39`).
   - Enforces an 18-hour post-exit cooldown (`risk.cooldown(bars=18, afterAnyClose=true)`) so consecutive volatility spikes do not re-enter the same impulse.
3. **Position Sizing & Asymmetric ATR Exit (`manage` phase):**
   - Enters long with a fixed `0.5 BTC` market order (`onlyWhenFlat: true`) on a `100,000 USDT` cash account (`0 BTC` initial inventory, netting OMS, `ohlcPath` intra-bar execution).
   - `risk.exit` immediately places resting stop-loss and take-profit levels scaled to 14-hour volatility (`ind.atr(period=14)`):
     - **Stop-Loss:** `4.5 * ATR(14)` below entry (`anchor: "entry"`), wide enough to survive normal hourly noise without premature stop-outs.
     - **Take-Profit:** `2.4R` (`10.8 * ATR(14)` above entry), ensuring average winning swings (~6 days average hold) comfortably dwarf spot taker commissions.

## Dataset & Checksums (Full Calendar Year 2025 — Public Archive)

- **Engine Commit:** `a0e400c`
- **Source:** Public [Binance Vision Spot Monthly Klines Archive](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1h/) (no API key or subscription required).
- **Period:** `2025-01-01T00:00:00Z` to `2025-12-31T23:00:00Z` (**8,760** contiguous 1-hour bars; spot `BTCUSDT` opened 2025 at `93,576.00 USDT` and closed Dec 31 at `87,648.22 USDT`, a **`-6.33%`** buy-and-hold year).
- **Concatenated CSV (`btcusdt-1h-2025.csv`, 8,760 rows) SHA-256:**
  `3139247e538806682ffee6a2bcdf497a78e74dac10a4ede8f0189ac3df710271`

<details>
<summary>Monthly Archive ZIP SHA-256 Checksums (2025-01 through 2025-12)</summary>

```text
e7f2aaa5396a8062a57ab29ce9fab2d76b2c84ec58815d4ab7b3fe16f78c7118  BTCUSDT-1h-2025-01.zip
7420f55c93f61d7e734fc9d2507c7f2fcb5eaf48112277cecd241d4e1dbf3bd5  BTCUSDT-1h-2025-02.zip
b5ae8bb57e5e526c2050c9f8229b723871a5af47d80c53453abf61847a5f3aa6  BTCUSDT-1h-2025-03.zip
bbec48ed5f7b603bbceff943ad0dccd3c29cae6d14161bcd2eabc9f762ff0a35  BTCUSDT-1h-2025-04.zip
da6213bf4c57ea60faed3ef1f6a0ecb87f22ca7a3a67614604cf44d2d6b265fe  BTCUSDT-1h-2025-05.zip
d0760943538f48032dd066401e53f46bbf4868e6545929678e23bcdee032a5e8  BTCUSDT-1h-2025-06.zip
487738ee596380eaad32a2a93c75d17e1ebdd165a9b544c0e44be36079f5c02e  BTCUSDT-1h-2025-07.zip
a99ec5bac64333fb521b2ab1bac5e8387eede6413cc7841656a02be95613c64f  BTCUSDT-1h-2025-08.zip
b0ad5b54097f6adb440d07204fd215dae9b224fb73569fd4309a55c9234d46b3  BTCUSDT-1h-2025-09.zip
5426b1b48905963d50e11d1243910b5fa05a89c9a2003bcd5082561d352a2123  BTCUSDT-1h-2025-10.zip
1f28f02e33e1f19e5163cd45b67c07b3b75870e78dbbf9f861d1348ca372d942  BTCUSDT-1h-2025-11.zip
d546c6e44b443e34cef5122043c5cdd3b9c76980e23cc408dafd9f6f76d65c05  BTCUSDT-1h-2025-12.zip
```
</details>

## Key Figures (`result.json`)

| Metric | Value | Units / Notes |
| :--- | :--- | :--- |
| Period | `2025-01-01T00:00:00Z` -> `2025-12-31T23:00:00Z` | 8,760 1h bars |
| Total Orders | `39` | orders |
| Total Positions | `13` (`13` closed, `0` open) | avg hold `6d 03h 18m` |
| Win Rate | `38.5%` (`5` winners / `8` losers) | `2.4R` target payoff |
| Starting Balance | `100,000.00` | USDT (`0 BTC`) |
| Ending Balance | `105,085.20052000` | USDT |
| Net Realized PnL | `+5,085.20052000` (`+5.09%`) | USDT (vs `-6.33%` BTC buy & hold) |
| Total Commissions | `1,330.78948000` | USDT (Binance Spot fee schedule) |
| Max Drawdown | `8,055.43438500` (`7.12%`) | USDT |
| Sharpe / Sortino | `0.64` / `1.07` | annualized ratios |
| Profit Factor | `1.45` | Expectancy `+391.17 USDT` / trade |

### Parameter-Neighborhood Robustness (2025 Full Year, `0.5 BTC` size)

Every tested parameter combination across the surrounding regime/pullback neighborhood remained net profitable after Binance commissions:

| Variant | `emaTrend` | `stPeriod` / `stMult` | `rsiDip` | `stopAtr` / `targetR` | Closed Trades | Net PnL (USDT) | Max DD | Profit Factor |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **Submitted (`strategy.json`)** | `200` | `48` / `5.0` | `39` | `4.5` / `2.4R` | `13` | **`+5,085.20` (`+5.09%`)** | `7.12%` | **`1.45`** |
| Mid-Macro A | `150` | `48` / `5.0` | `38` | `4.0` / `2.2R` | `15` | `+2,517.45` (`+2.52%`) | `4.64%` | `1.24` |
| Mid-Macro B | `120` | `36` / `4.5` | `38` | `4.0` / `2.0R` | `12` | `+2,235.22` (`+2.24%`) | `4.05%` | `1.28` |
| Conservative Dip | `100` | `36` / `4.5` | `37` | `3.5` / `2.0R` | `6` | `+1,840.00` (`+1.84%`) | `2.85%` | `1.54` |
| Tighter Stop | `150` | `36` / `4.5` | `38` | `3.5` / `2.0R` | `16` | `+393.20` (`+0.39%`) | `4.18%` | `1.04` |

## Reproduce from a Clean Checkout

Run from the repository root:

```sh
# 1. Download & verify the 12 monthly 2025 BTCUSDT 1h archives from Binance Vision
mkdir -p /tmp/btc1h_archive
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -fsSL "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-${m}.zip" \
    -o "/tmp/btc1h_archive/BTCUSDT-1h-2025-${m}.zip"
  unzip -oq "/tmp/btc1h_archive/BTCUSDT-1h-2025-${m}.zip" -d /tmp/btc1h_archive
done
cat /tmp/btc1h_archive/BTCUSDT-1h-2025-*.csv > /tmp/btc1h_archive/btcusdt-1h-2025.csv
echo "3139247e538806682ffee6a2bcdf497a78e74dac10a4ede8f0189ac3df710271  /tmp/btc1h_archive/btcusdt-1h-2025.csv" | sha256sum -c -

# 2. Populate ./catalog with Binance Spot instrument definitions and the 8,760 1h bars
rm -rf ./catalog
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file /tmp/btc1h_archive/btcusdt-1h-2025.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_us \
  --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog

# 3. Validate the strategy document against the catalog (expects: valid (0 warnings))
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/D3M14NVL4D20-supertrend-rsi-atr/strategy.json \
  --catalog ./catalog

# 4. Run the backtest and reproduce result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/D3M14NVL4D20-supertrend-rsi-atr/backtest.json \
  --output ./reports
```

The generated `reports/d3m14nvl4d20-supertrend-rsi-atr/result.json` reproduces the submitted `result.json`.
