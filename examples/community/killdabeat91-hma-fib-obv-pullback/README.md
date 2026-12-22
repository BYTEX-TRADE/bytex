# HMA Trend Swing-Fibonacci OBV Pullback (`ETHUSDT` 4h Spot)

A long-only trend-pullback strategy document (BYTEX schema v2.0) for Binance `ETHUSDT` on 4-hour candles (`bx-market:v2/BINANCE/ETHUSDT`).

## Trading Idea

Strong spot uptrends rarely move in straight lines; chasing breakouts leaves stops wide and drawdowns deep, while buying falling knives during bearish regimes gets whipsawed. This strategy waits for confirmed bullish trend structure and enters only when price retraces into a defined Fibonacci pocket backed by returning volume flow:

1. **Trend regime (`scan` phase):**
   - `ind.hma(100)` has positive 6-bar slope (`ind.slope`), confirming a rising intermediate trend with lower lag than a plain SMA.
   - Directional movement (`ind.adx(14)`) shows buyers in control (`plusDi > minusDi`).
2. **Structure & pullback location:**
   - `level.swing(strength = 3)` identifies the latest confirmed pivot high and pivot low.
   - `level.fib(direction = "up")` computes the Fibonacci retracement levels of that swing impulse.
   - `cond.inBand` requires the bar close to sit inside the `23.6%` to `61.8%` retracement pocket (`fib:r618 <= close <= fib:r236`). If swing pivots are temporarily inverted (`high <= low`), `r618 >= r236` and `cond.inBand` rejects the setup automatically.
3. **Volume & candle confirmation:**
   - `ind.obv` with positive 4-bar `ind.slope` confirms spot accumulation returning on the pullback.
   - Bullish bar close (`close > open`) avoids catching a still-falling candle.
4. **Risk gates & execution:**
   - `risk.cooldown(6)` pauses new entries for 6 bars (24 hours) after a losing trade.
   - `risk.dailyLoss(3% of free balance)` halts entries for the rest of the UTC day if daily realized losses reach 3%.
   - `act.order` enters long at market with `riskPercent = 1.0%` sizing measured to `swing:low`, capped at `maxPercentOfBalance = 35%` so tight swings never over-concentrate equity.
   - `risk.exit` places a reduce-only stop at `swing:low - 1.0 * ATR(14)`, a take-profit limit at `2.5R`, an ATR trailing stop (`2.0 * ATR` behind close once `+1.2R` is reached), and a `48`-bar (8-day) time stop.
   - Two phases (`scan` and `manage`) transition on `buy:filled` and `protect:closed`.

## Market, Dataset, and Assumptions

- **Engine commit:** BYTEX Engine 1.0.1, `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`
- **Market:** `bx-market:v2/BINANCE/ETHUSDT` (Binance spot)
- **Candle series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider`
- **Period:** `2025-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (`2,190` closed 4h bars)
- **Account:** Cash account, starting balance `100,000.00 USDT`
- **Fees & fills:** Binance spot instrument fees (`0.10%` maker / `0.10%` taker), `barExecution: "ohlcPath"`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`
- **Parameter overrides:** None (all defaults from `strategy.json`)

## Reproduce the Run

Run all commands from the repository root.

### 1. Build the CLI

```sh
dotnet build src/Bytex.Cli -c Release
```

### 2. Validate the Strategy Document

```sh
dotnet run --project src/Bytex.Cli -c Release --no-build -- documents validate --document examples/community/killdabeat91-hma-fib-obv-pullback/strategy.json
```

Expected output: `HMA Trend Swing-Fibonacci OBV Pullback: valid (0 warnings)`.

### 3. Prepare the 2025 Binance Vision ETHUSDT 4h Catalog

Download the 12 public monthly kline archives for `ETHUSDT` 4h in 2025 from `https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/` (no API key or subscription required), fetch the Binance spot instrument definition, and import into `./catalog`:

```powershell
New-Item -ItemType Directory -Force -Path .\data-ethusdt\zips, .\data-ethusdt\csv, .\catalog | Out-Null

dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

1..12 | ForEach-Object {
  $m = "{0:D2}" -f $_
  $zip = ".\data-ethusdt\zips\ETHUSDT-4h-2025-$m.zip"
  Invoke-WebRequest -Uri "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/ETHUSDT-4h-2025-$m.zip" -OutFile $zip
  Expand-Archive -Path $zip -DestinationPath .\data-ethusdt\csv -Force
  dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog import-csv `
    --path ./catalog `
    --file ".\data-ethusdt\csv\ETHUSDT-4h-2025-$m.csv" `
    --kind bars `
    --instrument bx-market:v2/BINANCE/ETHUSDT `
    --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider `
    --timestamp-format unix_us `
    --no-header `
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
}

dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog consolidate --path ./catalog --kind bars --key bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider
dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog check --path ./catalog
```

Validate with the catalog attached:

```sh
dotnet run --project src/Bytex.Cli -c Release --no-build -- documents validate --document examples/community/killdabeat91-hma-fib-obv-pullback/strategy.json --catalog ./catalog
```

#### Dataset SHA-256 Checksums

| Month | Rows | Archive `.zip` SHA-256 | Extracted `.csv` SHA-256 |
| --- | ---: | --- | --- |
| 2025-01 | 186 | `15dc4c8e426e7cd57367cd66a14515d87a2e710a14f99471ef03a6c2206419a2` | `9f94740c8b739a44e991a712ebb45714f3cfb8972536a7a40d9ff59641ed0232` |
| 2025-02 | 168 | `11685fcda1efc3a49b65dcf025488c4c5324a0b6ebb10c5c9962b5a8d94fea75` | `1101f2059c2b87e06443e265f396f178a89ac0b668885a16d70816ed8614b468` |
| 2025-03 | 186 | `afec898d0161add484b3ac2ad4bc98405ff0d645ef361e84bd76001697d90319` | `1712704ee8bba6617730efb9ce01bd4db385033fc425be2464ecf1915a1d46fd` |
| 2025-04 | 180 | `8ff172c8bcdd0f5ffef4d3d1ccf6abd54d78cd831eba6a2bfcd534d18a651d6d` | `7cd396ea48f49eedcdf5854447313ca39eec8a524b1158e9d7ce9fc4da65f8c7` |
| 2025-05 | 186 | `197445d5d2ffb52184b9d7732c46bd008dd69f10635f9ca9a7f5cc16913e121c` | `bc29e9a0a5a7b929e8ee9ebb012c8cb1cd69d57d547ee71da7b0cd2755c9d303` |
| 2025-06 | 180 | `726c2597e1ed06cbadb0b310540f5542c104cd15cf7b30b5a2a18c60e63eb0b1` | `db24d30c682f2d51b8f76410de9447721daa64659b248fbb2778e32bcdf1a311` |
| 2025-07 | 186 | `8a0b8d32bd0c31908a639ea56976d9c3e4db96567b658517acfaaf21b0bb388e` | `17045a2ed3c7f6de2a7d64498723e242f411a5a234c8a49256ca36c37a3b9c18` |
| 2025-08 | 186 | `cb56e207506e6db6018e40b0af8d17857d5eafb6fb2adb484bfa701bee8de211` | `7c9ea649b4a65a6e71dcc65f108dbcd6a5b6fb0eb54b0972997df1f3f83631d9` |
| 2025-09 | 180 | `d3b105a3166a82f9f32236dafbcacd8ecee73e5aceb245ea568f8c6dcb923dca` | `040a2c582df40cab8c4d79ec1263dd2b33602e477621bbff567907268af8dfe5` |
| 2025-10 | 186 | `363ec30e786b469b69935f1d9ca1fd71a8412c05d2fce33d16ac15b837eb45c6` | `fbb84f6d5a56dfb9ba63aaafd780207afd5537067b96f835540f53facb39ebd9` |
| 2025-11 | 180 | `17e5cb5472a07d500e0c5a39b44b87287b3704601377d0afe4f5804b19095028` | `6f98822ed03b668c5c5ef8765a4ba8bd7b923cf2b58080bc4e70e2b4a7c856b5` |
| 2025-12 | 186 | `0f680482e711232f7e7dc291d5f309a94d784c48f25293d94cb59f7c147f9d0a` | `83a80fde26437ba76f82341a53fc7f53e7c9bcdcba44cff1c800a17709fecf0f` |

### 4. Run the Backtest

```sh
dotnet run --project src/Bytex.Cli -c Release --no-build -- backtest --config examples/community/killdabeat91-hma-fib-obv-pullback/backtest.json --output ./reports
```

The engine writes `reports/killdabeat91-hma-fib-obv-pullback-2025/result.json`, which matches the submitted `result.json` across reruns (identical orders, fills, balances, and statistics).

## Reported Figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (4h bars) | `2,190` | bars |
| Total orders | `72` | orders |
| Total fills | `43` | fills |
| Positions | `22` (`21` closed, `1` open at year-end) | positions |
| Win rate (closed) | `42.9%` (`9` winners / `12` losers) | percent |
| Starting balance | `100,000.00` | USDT |
| Ending cash balance | `61,902.13` | USDT |
| Ending ETH position (open) | `11.2206` | ETH |
| Total equity (cash + marked ETH) | `95,245.71` | USDT |
| Realized PnL | `-4,534.03` | USDT |
| Unrealized PnL | `-220.26` | USDT |
| Total PnL (net of fees) | `-4,754.29` (`-4.75%`) | USDT |
| Commissions paid (0.10% spot) | `1,141.09` | USDT |
| Maximum drawdown | `8,098.31` (`8.07%`) | USDT |
| Profit factor | `0.73` | ratio |
| Sharpe / Sortino ratio | `-0.46` / `-0.67` | ratio |
| Expectancy per closed trade | `-214.31` | USDT |

### Interpreting the Run

Across 2025, `ETHUSDT` spot declined roughly `-11.4%` (`3,355.20` -> `2,971.64 USDT`) with a mid-year drawdown exceeding `-50%`. The strategy stayed flat through most of the prolonged downtrends, kept peak-to-trough drawdown contained at `8.07%`, and generated a gross loss of `-3,613.20 USDT` before commissions, which standard `0.10%` Binance spot taker/maker fees (`1,141.09 USDT` across 43 fills) widened to a net return of `-4.75%`. Lower fee tiers or limit-entry pullback fills at the Fibonacci `r382`/`r500` levels are natural next experiments via `bytex search`.
