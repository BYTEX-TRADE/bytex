# Trend-Gated MFI Safety Order Ladder (`LINKUSDT` 4h)

A two-phase BYTEX version 2 strategy document (`strategy.json`) combining a macro EMA trend gate and Money Flow Index (`ind.mfi`) flush signal with an ATR-scaled post-only safety-order ladder (`act.dca`) and `averageEntry`-anchored exit management (`risk.exit`).

## Strategy design

| Component | Details |
|---|---|
| **Market** | `bx-market:v2/BINANCE/LINKUSDT` (Binance Spot, `CurrencyPair`, maker/taker `0.10%` / `0.10%`) |
| **Timeframe** | 4-hour bars (`bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider`) |
| **Dataset** | Full-year 2025 Binance public archive (`2,190` bars, `2025-01-01T00:00Z` -> `2025-12-31T20:00Z`) |
| **Direction** | Long only (`act.order` market base entry + `act.dca` post-only limit rungs) |
| **Base entry** | All of: (1) `ind.ema(12) > ind.ema(36)`, (2) `ind.mfi(14) < 35`, (3) `risk.exposure(25000 USDT)` ok, (4) `risk.cooldown(6 bars after loss)` ok |
| **Safety ladder (`act.dca`)** | Triggered on `buy:filled`: up to `3` post-only limit buy rungs starting `1.2 * ATR(14)` below base fill, `stepScale: 1.4`, `volumeScale: 1.5`, `firstSize: 1.0`, capped by `maxTotalSize: 1200 LINK` |
| **Exit & risk rules (`risk.exit`)** | `anchor: averageEntry` (dynamically re-prices exits as safety rungs fill): Stop Loss at `6.0 * ATR(14)` below average entry, Take Profit at `+3.0%` above average entry, breakeven trail (`+0.2%` lock-in) after `0.8R`, and `30`-bar (5-day) time stop (`timeStopBars: 30`) |
| **Position sizing** | Base order `2,500 USDT` notional (`maxPercentOfBalance: 10`, `maxNotional: 5000 USDT`) |
| **Phases** | `scan` (evaluates entry signals while flat) -> `manage` on `buy:filled` -> `scan` on `protect:closed` |

## Reproduce the run

Tested on BYTEX commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`). From the repository root:

```bash
# 1. Fetch Binance Spot instrument definitions (no API keys required)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download and normalize all 12 monthly 2025 LINKUSDT 4h archives (microsecond timestamps converted to unix_ms)
python -c "
import io, urllib.request, zipfile
with open('LINKUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='
') as out:
    out.write('timestamp,open,high,low,close,volume
')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/LINKUSDT/4h/LINKUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode('utf-8').splitlines():
            if not line.strip(): continue
            c = line.split(',')
            out.write(f'{int(c[0]) // 1000},{c[1]},{c[2]},{c[3]},{c[4]},{c[5]}
')
"

# 3. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./LINKUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/LINKUSDT \
  --candle-series bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate the v2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xyzyrai-dca-atr-safety-ladder/strategy.json \
  --catalog ./catalog

# 5. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/xyzyrai-dca-atr-safety-ladder/backtest.json \
  --output ./reports
```

The Engine writes `reports/xyzyrai-dca-atr-safety-ladder/result.json`. Running the backtest twice produces identical financial figures, fills, and equity curves.

## Reported figures (`result.json`)

| Metric | Value | Units / Notes |
|---|---:|---|
| Iterations / bars processed | `2,190` | 4h bars (`2025-01-01T00:00Z` -> `2025-12-31T20:00Z`) |
| Total orders | `91` | Base market entries, safety limit rungs, and re-priced exits across 15 campaigns |
| Positions | `15` | `15` closed, `0` open |
| Win rate | `93.33%` | `14` winners, `1` loser |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `101,632.95` | `USDT` (`101632.9494229 USDT`) |
| Net realized PnL | `+1,632.95` | `USDT` (`+1.63%`) |
| Total commissions | `196.47` | `USDT` (`0.10%` Binance Spot maker/taker rate) |
| Maximum drawdown | `1,674.78` | `USDT` (`1.67%`) |
| Sharpe / Sortino | `0.67` / `1.03` | Annualized risk-adjusted ratios from `result.json` |
| Profit factor / Expectancy | `3.27` / `+108.86` | `USDT` per campaign |

## Dataset checksums (`SHA-256`)

- Combined normalized CSV `LINKUSDT-4h-2025.csv` (`2,190` rows): `a5a530eb7b687dbc9dedf66cfa91aaab604b805ae303644855792f2eeaca1aa6`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
|---|---:|---|---|
| `LINKUSDT-4h-2025-01.zip` | `186` | `9bfe8b9b5c60c5124b6f9a09c6e8aa2d830eeaeaf775751baa400c354a8b9828` | `28e32154f0e2955b2bf35a505165abcd9d1c3cdcd8d543aebede06c8cace2239` |
| `LINKUSDT-4h-2025-02.zip` | `168` | `640baade3ed58ed35383e7d31b775718158b38f09cdada64613bd3d658ea69e8` | `10eefe4ec131bd6234be33e7ca82cf3bdfd0bab438ed66d6a7d8f7c5f257fe61` |
| `LINKUSDT-4h-2025-03.zip` | `186` | `f2ef7947cdd688b1874536bf905d5a6b649883bf0355472e1544d6834fa4bd1a` | `ad6b1c7c823108f194e6a2bc7616fb3bb3aa7f9dce09851308505aa638cdf4b6` |
| `LINKUSDT-4h-2025-04.zip` | `180` | `5be82e9fa24a6ca76fa898ccf6ce304a069d57ff304a5ca6b2f34f3e503b16d7` | `ef2fc6b62cea9eb0ecc1c73ec16d98e35bd427b146f778228429d44afa4c9534` |
| `LINKUSDT-4h-2025-05.zip` | `186` | `dbc63d32864dffaa1222abf0da21214e0fbd573a26e24bdc212004592e966d5a` | `acfea390439a4f77d15c05b1c2d6d8acf21718726b33892bf1cde81ec91ba4cd` |
| `LINKUSDT-4h-2025-06.zip` | `180` | `588263efdc1d3eca7b0ebce26465c13fe1829786c1519cca4e773f440797301a` | `3123afb226a6fdbc61e91fa5ee22b3edf44aeb0d425ba57b1226f0cb87e2dab5` |
| `LINKUSDT-4h-2025-07.zip` | `186` | `28183315327f25ebbad217507bc7ede8211f86aa696e7a2d4f4af23c3d5f8fa3` | `76cbb319772657ffc076d34d1aa4a8169c7712435a6201f03f16e6796775d732` |
| `LINKUSDT-4h-2025-08.zip` | `186` | `0e7b2c6a1c323f302d0ab125c143b48daf338d7427f62afb36b39b2ad73a8c68` | `a4f2804b08213ba54e61d3b2cb0671a9fdea3b6a6d28e710631c6424478bd8b0` |
| `LINKUSDT-4h-2025-09.zip` | `180` | `ae296265cd2c94a34e1fdd8a01ab1fc5964bc1998907e1abc909dea6b41130dc` | `ebd273034aa2ab9ad0860007aec885824b34940bd54ed0012fb2b7d5d2e4e7c7` |
| `LINKUSDT-4h-2025-10.zip` | `186` | `e2c52f902d8a08a3a7fda99d7d00ce368935be72c7cfb35dae609b98360d0fc3` | `5d8d92e6d9f65d59e6ac73d34f274976a8167cab5127a2232906529a6da50636` |
| `LINKUSDT-4h-2025-11.zip` | `180` | `8a0941c717485a442772f0d3cddf2716db595f95c8171168aedd78f307c1814e` | `9043363e80b91d14fa6b6647c29b7c342f4d59cf9fff1d498cc46b7eae55a3a0` |
| `LINKUSDT-4h-2025-12.zip` | `186` | `88076ef0ebf4f33a5574a6b8681d985ae11896b5cb5479f41402a6c89a046d09` | `0f391a6731b5bcdc9db4d67a92f3f4fbfe44426862c793d3468a1ce67dbb0a43` |
