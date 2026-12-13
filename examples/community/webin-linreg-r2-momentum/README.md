# Linear Regression R-Squared Trend Pullback (`ETHUSDT` 4h)

A two-phase (`entry` -> `manage`) long-only trend-quality pullback continuation strategy implemented as a BYTEX v2 strategy document for Binance Spot `ETHUSDT` on 4-hour candles.

## Trading idea

Classic moving-average pullback systems fire just as frequently during choppy ranges as during orderly trends. This strategy uses rolling least-squares goodness-of-fit (`ind.linreg` `rSquared`) to restrict entries to statistically linear uptrends.

1. **Phase 1 — `entry` (trend-quality regime + regression reclaim):** Enters long on a bar-close cross of `close` back above the `30`-bar linear regression value (`cond.cross`) **only when all regime and risk gates align**:
   - Orderly linear fit: `ind.linreg(30)` `rSquared >= 0.45` and `slope > 0`
   - Macro alignment: `close > EMA(100)`
   - Directional freshness: `ind.aroon(25)` `up > down`
   - Momentum confirmation: `ind.cmo(14) >= 15`
   - Risk gates: `risk.cooldown` (`4` bars after a loss) and `risk.dailyLoss` (`2.5%` of free balance)
2. **Phase 2 — `manage` (risk sizing & breakeven lock-in):**
   - **Position sizing:** `riskPercent = 1.0%` of equity sized to `2.5 x ATR(14)`, capped at `maxPercentOfBalance = 40%`.
   - **Exit rules (`risk.exit`):** Initial stop `2.5 x ATR(14)` below entry, profit target at `3.0 R`, stop moved to breakeven `+0.25%` once `+1.2 R` is reached, and a `48`-bar (`8`-day) time stop.

## Market data and reproduction

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Market:** Binance Spot `ETHUSDT` (`bx-market:v2/BINANCE/ETHUSDT`)
- **Candle series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider` (`2,190` closed 4h bars covering `2025-01-01T00:00:00Z` through `2025-12-31T20:00:00Z`)
- **Account & execution:** Cash account, `100,000.00 USDT` starting balance, `barExecution: "ohlcPath"`, `fillModelSeed: 42`, Binance Spot stored fees (`0.10%` maker / `0.10%` taker)
- **Data source:** Public Binance Vision monthly kline archives (`https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/ETHUSDT-4h-2025-MM.zip`, no subscription or API key required). Note that 2025 Binance Vision archives store `open_time` in microseconds (`16` digits); divide by `1000` to convert to `unix_ms` before importing.

### Exact reproduction commands (from repository root)

```bash
# 1. Fetch Binance Spot instrument definitions (no API keys needed)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download and concatenate the 12 monthly 2025 4h archives into ./ETHUSDT-4h-2025.csv (unix_ms timestamps)
python -c "
import io, urllib.request, zipfile
with open('ETHUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='\n') as out:
    out.write('timestamp,open,high,low,close,volume\n')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/ETHUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode().splitlines():
            p = line.split(',')
            ts = int(p[0])
            ts_ms = ts // 1000 if ts > 10**14 else ts
            out.write(f'{ts_ms},{p[1]},{p[2]},{p[3]},{p[4]},{p[5]}\n')
"

# 3. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./ETHUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate the strategy document (standalone and against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/webin-linreg-r2-momentum/strategy.json --catalog ./catalog

# 5. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/webin-linreg-r2-momentum/backtest.json --output ./reports
```

The Engine writes `./reports/webin-linreg-r2-momentum-2025/result.json`. Rerunning reproduces all fills, balances, commissions, drawdown, and performance ratios identically.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Period | `2025-01-01` -> `2025-12-31` | `2,190` 4h bars |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `96,088.66` | `USDT` |
| Net realized PnL | `-3,911.34` (`-3.91%`) | `USDT` |
| Total commissions paid | `380.14` | `USDT` |
| Orders / Fills / Closed positions | `31` / `20` / `10` | count |
| Win rate (Winners / Losers) | `30.0%` (`3` / `7`) | % / count |
| Maximum drawdown | `5,075.63` (`5.02%`) | `USDT` / % |
| Sharpe ratio | `-0.86` | annualized |
| Sortino ratio | `-1.10` | annualized |
| Profit factor | `0.45` | ratio |
| Expectancy per trade | `-391.13` | `USDT` |
| `ETHUSDT` 2025 buy-and-hold reference | `3,337.78` -> `2,971.64` (`-10.97%`, max DD `63.01%`) | `USDT` / % |

## Honest assessment and limitations

- Full-year 2025 `ETHUSDT` experienced a severe `-63.01%` peak-to-trough drawdown and finished `-10.97%` (`3,337.78` -> `2,971.64 USDT`). By requiring positive regression slope, `R^2 >= 0.45`, and price above `EMA(100)`, the strategy stayed completely flat through the Q1–Q2 collapse and kept max drawdown to `5.02%` (`-3.91%` net including `380.14 USDT` in fees).
- Sample size is small (`10` closed trades, `3` winners / `7` losers, `30.0%` win rate, profit factor `0.45`) because high `R^2` and macro trend alignment occurred only during brief 2025 ETH rallies.
- Before trading live, evaluate across a multi-year ETH dataset (2021–2025) and examine whether a gentler `R^2` threshold or trailing stop captures sustained mid-cycle runs better than a fixed `3.0 R` target.

## Dataset verification checksums (`SHA-256`)

- Combined normalized CSV `ETHUSDT-4h-2025.csv` (`2190` rows): `20a7d119aa83a0bdacc10a5a8f0355af827420645f647e9648c74d6f56bf62df`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
| --- | ---: | --- | --- |
| `ETHUSDT-4h-2025-01.zip` | `186` | `15dc4c8e426e7cd57367cd66a14515d87a2e710a14f99471ef03a6c2206419a2` | `9f94740c8b739a44e991a712ebb45714f3cfb8972536a7a40d9ff59641ed0232` |
| `ETHUSDT-4h-2025-02.zip` | `168` | `11685fcda1efc3a49b65dcf025488c4c5324a0b6ebb10c5c9962b5a8d94fea75` | `1101f2059c2b87e06443e265f396f178a89ac0b668885a16d70816ed8614b468` |
| `ETHUSDT-4h-2025-03.zip` | `186` | `afec898d0161add484b3ac2ad4bc98405ff0d645ef361e84bd76001697d90319` | `1712704ee8bba6617730efb9ce01bd4db385033fc425be2464ecf1915a1d46fd` |
| `ETHUSDT-4h-2025-04.zip` | `180` | `8ff172c8bcdd0f5ffef4d3d1ccf6abd54d78cd831eba6a2bfcd534d18a651d6d` | `7cd396ea48f49eedcdf5854447313ca39eec8a524b1158e9d7ce9fc4da65f8c7` |
| `ETHUSDT-4h-2025-05.zip` | `186` | `197445d5d2ffb52184b9d7732c46bd008dd69f10635f9ca9a7f5cc16913e121c` | `bc29e9a0a5a7b929e8ee9ebb012c8cb1cd69d57d547ee71da7b0cd2755c9d303` |
| `ETHUSDT-4h-2025-06.zip` | `180` | `726c2597e1ed06cbadb0b310540f5542c104cd15cf7b30b5a2a18c60e63eb0b1` | `db24d30c682f2d51b8f76410de9447721daa64659b248fbb2778e32bcdf1a311` |
| `ETHUSDT-4h-2025-07.zip` | `186` | `8a0b8d32bd0c31908a639ea56976d9c3e4db96567b658517acfaaf21b0bb388e` | `17045a2ed3c7f6de2a7d64498723e242f411a5a234c8a49256ca36c37a3b9c18` |
| `ETHUSDT-4h-2025-08.zip` | `186` | `cb56e207506e6db6018e40b0af8d17857d5eafb6fb2adb484bfa701bee8de211` | `7c9ea649b4a65a6e71dcc65f108dbcd6a5b6fb0eb54b0972997df1f3f83631d9` |
| `ETHUSDT-4h-2025-09.zip` | `180` | `d3b105a3166a82f9f32236dafbcacd8ecee73e5aceb245ea568f8c6dcb923dca` | `040a2c582df40cab8c4d79ec1263dd2b33602e477621bbff567907268af8dfe5` |
| `ETHUSDT-4h-2025-10.zip` | `186` | `363ec30e786b469b69935f1d9ca1fd71a8412c05d2fce33d16ac15b837eb45c6` | `fbb84f6d5a56dfb9ba63aaafd780207afd5537067b96f835540f53facb39ebd9` |
| `ETHUSDT-4h-2025-11.zip` | `180` | `17e5cb5472a07d500e0c5a39b44b87287b3704601377d0afe4f5804b19095028` | `6f98822ed03b668c5c5ef8765a4ba8bd7b923cf2b58080bc4e70e2b4a7c856b5` |
| `ETHUSDT-4h-2025-12.zip` | `186` | `0f680482e711232f7e7dc291d5f309a94d784c48f25293d94cb59f7c147f9d0a` | `83a80fde26437ba76f82341a53fc7f53e7c9bcdcba44cff1c800a17709fecf0f` |
