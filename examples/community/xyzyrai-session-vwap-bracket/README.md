# Session VWAP Reclaim Contingent Bracket (`BTCUSDT` 4h)

A two-phase BYTEX version 2 strategy document (`strategy.json`) that trades intraday/4-hour reclaims above the daily UTC session VWAP during liquid market hours, filtered by multi-day EMA alignment, directional ADX strength, session-low structural support, daily loss limits, and post-loss cooldowns, with ATR-calibrated contingent OCO bracket orders.

## Strategy design

| Component | Details |
|---|---|
| **Market** | `bx-market:v2/BINANCE/BTCUSDT` (Binance Spot, `CurrencyPair`, maker/taker `0.10%` / `0.10%`) |
| **Timeframe** | 4-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`) |
| **Dataset** | Full-year 2025 Binance public archive (`2,190` bars, `2025-01-01T00:00Z` -> `2025-12-31T20:00Z`) |
| **Direction** | Long only (`act.bracket`, `onlyWhenFlat: true`) |
| **Entry conditions** | All of: (1) `bars:close` crosses above `level.vwapBands:vwap` (daily reset, `barClose` confirmation), (2) UTC time inside `04:00`–`22:00` (`cond.time.window`), (3) `bars:close > level.session:low` (00:00 UTC boundary), (4) `ind.ema(12) > ind.ema(48)`, (5) `ind.adx(14) >= 20` and `+DI > -DI`, (6) `risk.dailyLoss(1500 USDT)` ok, (7) `risk.cooldown(6 bars)` ok |
| **Exit & risk rules** | Contingent OCO `act.bracket` submitted atomically on entry: Stop Loss at `close - 2.0 * ATR(14)` and Take Profit at `close + 3.5 * ATR(14)` (`1.75R` reward-to-risk) |
| **Position sizing** | `riskPercent: 0.5` (`0.5%` of free USDT equity per trade based on entry-to-stop distance), capped at `maxPercentOfBalance: 60` and `maxNotional: 60000 USDT` |
| **Phases** | `scan` (evaluates entry signals while flat) -> `manage` on `bracket:filled` -> `scan` on `bracket:closed` |

## Reproduce the run

Tested on BYTEX commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`). From the repository root:

```bash
# 1. Fetch Binance Spot instrument definitions (no API keys required)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download and normalize all 12 monthly 2025 BTCUSDT 4h archives (microsecond timestamps converted to unix_ms)
python -c "
import io, urllib.request, zipfile
with open('BTCUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='
') as out:
    out.write('timestamp,open,high,low,close,volume
')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode('utf-8').splitlines():
            if not line.strip(): continue
            c = line.split(',')
            out.write(f'{int(c[0]) // 1000},{c[1]},{c[2]},{c[3]},{c[4]},{c[5]}
')
"

# 3. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./BTCUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate the v2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xyzyrai-session-vwap-bracket/strategy.json \
  --catalog ./catalog

# 5. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/xyzyrai-session-vwap-bracket/backtest.json \
  --output ./reports
```

The Engine writes `reports/xyzyrai-session-vwap-bracket/result.json`. Running the backtest twice produces identical financial figures, fills, and equity curves.

## Reported figures (`result.json`)

| Metric | Value | Units / Notes |
|---|---:|---|
| Iterations / bars processed | `2,190` | 4h bars (`2025-01-01T00:00Z` -> `2025-12-31T20:00Z`) |
| Total orders / fills | `84` | `28` bracket entries + `28` closed brackets |
| Positions | `28` | `28` closed, `0` open |
| Win rate | `46.43%` | `13` winners, `15` losers (`1.75R` target vs `1.0R` stop) |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `102,567.88` | `USDT` (`102567.88254396 USDT`) |
| Net realized PnL | `+2,567.88` | `USDT` (`+2.57%`) |
| Total commissions | `1,287.62` | `USDT` (`0.10%` Binance Spot maker/taker rate) |
| Maximum drawdown | `3,380.09` | `USDT` (`3.34%`) |
| Sharpe / Sortino | `0.61` / `0.97` | Annualized risk-adjusted ratios from `result.json` |
| Profit factor / Expectancy | `1.31` / `+91.71` | `USDT` per trade |

## Dataset checksums (`SHA-256`)

- Combined normalized CSV `BTCUSDT-4h-2025.csv` (`2,190` rows): `5bac19e30d8d176b3b78668cc8758f5aa1f6805320cf6f5e658aa350a4e4dd3b`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
|---|---:|---|---|
| `BTCUSDT-4h-2025-01.zip` | `186` | `a410122c029a07931b639bcd96a304ea81904ab4dfcf2d88c016158190102520` | `502757e83b79e640ac26111150ed0a61719c4acf991317c38bd4543affa0cfe9` |
| `BTCUSDT-4h-2025-02.zip` | `168` | `e6454bd1819f944bb05571ec8cc7bc92e8b6ff996c83f5642f3c8e044784f6a5` | `69354d1bffb89b521b3f2f1200057f1203127b5bf864511a9d302e3f6ed58add` |
| `BTCUSDT-4h-2025-03.zip` | `186` | `3d6d47445370c9d502745795e71e6afffcfba828b7f86cf29124f35c53386b4d` | `393682c7de94474d11cb68722c19503d472ea84f7491288b58d7639183e7f24d` |
| `BTCUSDT-4h-2025-04.zip` | `180` | `9f6e855ddc56c08ccac71d78013d0266bccac0fa90344390b14d0f39eb213c4d` | `39f76d0719ab15770dc2977d5594d8314aee8ed0775a220476f2990de6114177` |
| `BTCUSDT-4h-2025-05.zip` | `186` | `06fac0288f73445a2a4712d0e894faf9e8b4432c1cd78784cd0029d42ad9db1d` | `1d431023196978192a40ff1b3ce30f199bfeba3cdf45fa40f6ddb131e8b1dce4` |
| `BTCUSDT-4h-2025-06.zip` | `180` | `5cab49faa1bac414ebecdd05b205f0a83e166232bef1f188f705922b5cce215b` | `40dc83f5447c8a08594a0e7d9ab0cdad06e2e478c4bf015a8dccddc4a7387464` |
| `BTCUSDT-4h-2025-07.zip` | `186` | `33a477526f329218c72970ddf962b2b003e9412f04d9d2721e750491672cf36e` | `d1dae28d7623d52f0b12331a77e742725d537ece71f7f90e37c261037cf938ef` |
| `BTCUSDT-4h-2025-08.zip` | `186` | `4b0ba1c3f774ae5ba147275f69df1ee6f81f8389072172a0b94e9a02d37f766f` | `c3530cda3b4a57832d94bf8135cb7441a69f16532ff692f635366ff9e6621e98` |
| `BTCUSDT-4h-2025-09.zip` | `180` | `4f54ff411513e4592b96b96969df40a087a827f526dddb2df3a58fd30dd7d7a4` | `8c8ba8b1a1c0832471bc6a56de1a1e259ef788a985e2467f1c2ec435ba113075` |
| `BTCUSDT-4h-2025-10.zip` | `186` | `52fa43b08d5a311b58b08392e6eae3f47307735d47f674c4adffa668d7435be6` | `0022f16fe6d9f8fe923dbe01b53c7d11dcb20216972ab1dc146435657b93a478` |
| `BTCUSDT-4h-2025-11.zip` | `180` | `8849aa7650fd23404eca0e4c94c4b35f9ec0cfc021d57343894fa3278a3dd924` | `b4cb997a2a0667448958973800c82d7d5dddd95c48a65f4f9a75e9823ea2b563` |
| `BTCUSDT-4h-2025-12.zip` | `186` | `82cee38a000ec6ef86f5f3bfda696ba5699f9872113dc2d38f387a266ab3b8fd` | `2cf75674111cc705b088a5d59ea14171ac4a72876a2d293b1a93f40ed88e0497` |
