# Volatility Squeeze MFI Breakout (`BTCUSDT` 4h)

A three-phase (`scan` -> `armed` -> `manage`) long-only volatility compression breakout strategy implemented as a BYTEX v2 strategy document for Binance Spot `BTCUSDT` on 4-hour candles.

## Trading idea

Breakouts out of prolonged volatility compression carry cleaner risk-reward than chasing extended bars, while false upside breaks inside macro downtrends are the primary source of whipsaw losses.

1. **Phase 1 — `scan` (compression detection):** Waits until Bollinger Bands (`20, 2.0`) contract completely inside the Keltner Channel (`20, 1.8 x ATR(14)`) for `3` consecutive closed 4h bars (`cond.holdFor`), then transitions to `armed`.
2. **Phase 2 — `armed` (volume & trend-aligned breakout):** Stays armed for up to `16` bars (`flow.timer`, reverting to `scan` on timeout). Enters long on a bar-close cross above the prior `20`-bar Donchian upper channel (`excludeCurrent: true`) **only if**:
   - Close is above macro trend `EMA(100)`
   - Volume-weighted buying pressure confirms: `MFI(14) >= 55`
   - Directional trend strength confirms: `ADX(14) >= 18` and `+DI > -DI`
   - Risk gates pass: `risk.cooldown` (`4` bars after a losing trade) and `risk.dailyLoss` (`2.5%` of free balance)
3. **Phase 3 — `manage` (risk sizing & trailing exit):**
   - **Position sizing:** `riskPercent = 1.0%` of equity to the `2.5 x ATR(14)` stop distance, capped by `maxPercentOfBalance = 40%`.
   - **Exit rules (`risk.exit`):** Initial stop `2.5 x ATR(14)` below entry, profit target at `3.0 R`, ATR trailing stop (`2.0 x ATR(14)` behind close) activated once unrealized profit reaches `+1.2 R`, and a `48`-bar (`8`-day) time stop.

## Market data and reproduction

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Market:** Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`)
- **Candle series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider` (`2,190` closed 4h bars covering `2025-01-01T00:00:00Z` through `2025-12-31T20:00:00Z`)
- **Account & execution:** Cash account, `100,000.00 USDT` starting balance, `barExecution: "ohlcPath"`, `fillModelSeed: 42`, Binance Spot stored fees (`0.10%` maker / `0.10%` taker)
- **Data source:** Public Binance Vision monthly kline archives (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-2025-MM.zip`, no subscription or API key required). Note that 2025 Binance Vision archives store `open_time` in microseconds (`16` digits); divide by `1000` to convert to `unix_ms` before importing.

### Exact reproduction commands (from repository root)

```bash
# 1. Fetch Binance Spot instrument definitions (no API keys needed)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download and concatenate the 12 monthly 2025 4h archives into ./BTCUSDT-4h-2025.csv (unix_ms timestamps)
python -c "
import io, urllib.request, zipfile
with open('BTCUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='\n') as out:
    out.write('timestamp,open,high,low,close,volume\n')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode().splitlines():
            p = line.split(',')
            ts = int(p[0])
            ts_ms = ts // 1000 if ts > 10**14 else ts
            out.write(f'{ts_ms},{p[1]},{p[2]},{p[3]},{p[4]},{p[5]}\n')
"

# 3. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./BTCUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate the strategy document (standalone and against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/webin-squeeze-mfi-breakout/strategy.json --catalog ./catalog

# 5. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/webin-squeeze-mfi-breakout/backtest.json --output ./reports
```

The Engine writes `./reports/webin-squeeze-mfi-breakout-2025/result.json`. Rerunning reproduces all fills, balances, commissions, drawdown, and performance ratios identically.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Period | `2025-01-01` -> `2025-12-31` | `2,190` 4h bars |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `96,103.45` | `USDT` |
| Net realized PnL | `-3,896.55` (`-3.90%`) | `USDT` |
| Total commissions paid | `789.42` | `USDT` |
| Orders / Fills / Closed positions | `35` / `22` / `11` | count |
| Win rate (Winners / Losers) | `27.3%` (`3` / `8`) | % / count |
| Maximum drawdown | `5,857.76` (`5.75%`) | `USDT` / % |
| Sharpe ratio | `-0.83` | annualized |
| Sortino ratio | `-1.28` | annualized |
| Profit factor | `0.49` | ratio |
| Expectancy per trade | `-354.23` | `USDT` |
| `BTCUSDT` 2025 buy-and-hold reference | `93,576.00` -> `87,648.22` (`-6.33%`, max DD `36.13%`) | `USDT` / % |

## Honest assessment and limitations

- Over full-year 2025, Binance Spot `BTCUSDT` finished down `-6.33%` (`93,576.00` -> `87,648.22 USDT`) with a `36.13%` peak-to-trough drawdown. This strategy held cash through the deepest Q1 and Q4 drawdowns (`5.75%` max drawdown, `-3.90%` net after `789.42 USDT` in `0.10%` Binance Spot fees).
- With only `11` closed trades across `2,190` 4h bars (`3` winners, `8` losers, `27.3%` win rate, profit factor `0.49`), this is a clean structural baseline rather than a finished live edge: several breakouts reversed inside the 2025 range before reaching `+1.2 R` trail activation.
- Natural next steps before live deployment would be out-of-sample testing on 2023–2024 data, testing partial profit taking at `1.5 R`, and comparing maker-limit breakout entries against taker market fills.

## Dataset verification checksums (`SHA-256`)

- Combined normalized CSV `BTCUSDT-4h-2025.csv` (`2190` rows): `5bac19e30d8d176b3b78668cc8758f5aa1f6805320cf6f5e658aa350a4e4dd3b`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
| --- | ---: | --- | --- |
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
