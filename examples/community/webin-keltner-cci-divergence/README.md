# Keltner Band CCI Bullish Divergence Reversal (`SOLUSDT` 4h)

A three-phase (`scan` -> `armed` -> `manage`) long-only mean-reversion reversal strategy implemented as a BYTEX v2 strategy document for Binance Spot `SOLUSDT` on 4-hour candles.

## Trading idea

Buying an oversold oscillator reading blindly catches falling knives during liquidations. Splitting setup detection from confirmation via BYTEX phases separates capitulation from actual buyer response.

1. **Phase 1 — `scan` (exhaustion setup):** Detects a bullish divergence between bar lows and `CCI(20)` over a `14`-bar lookback (`cond.pattern.divergence`) while `close < Keltner(20, 1.6).middle` and `CCI(20) <= -80`, then transitions to `armed`.
2. **Phase 2 — `armed` (reversal confirmation):** Remains armed for up to `8` bars (`flow.timer`, reverting to `scan` on timeout). Enters long when a bullish reversal candle (`close > open`) closes above the Keltner lower band (`close > kc:lower`) with `CCI(20) > -100`, gated by `risk.cooldown` (`4` bars after a loss) and `risk.dailyLoss` (`2.5%` of free balance).
3. **Phase 3 — `manage` (risk sizing & exit):**
   - **Position sizing:** `riskPercent = 1.0%` of equity sized to `2.2 x ATR(14)`, capped at `maxPercentOfBalance = 40%`.
   - **Exit rules (`risk.exit`):** Initial stop `2.2 x ATR(14)` below entry, profit target at `2.2 R`, breakeven lock-in (`+0.20%`) once `+1.0 R` is reached, and a `30`-bar (`5`-day) time stop.

## Market data and reproduction

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Market:** Binance Spot `SOLUSDT` (`bx-market:v2/BINANCE/SOLUSDT`)
- **Candle series:** `bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider` (`2,190` closed 4h bars covering `2025-01-01T00:00:00Z` through `2025-12-31T20:00:00Z`)
- **Account & execution:** Cash account, `100,000.00 USDT` starting balance, `barExecution: "ohlcPath"`, `fillModelSeed: 42`, Binance Spot stored fees (`0.10%` maker / `0.10%` taker)
- **Data source:** Public Binance Vision monthly kline archives (`https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/SOLUSDT-4h-2025-MM.zip`, no subscription or API key required). Note that 2025 Binance Vision archives store `open_time` in microseconds (`16` digits); divide by `1000` to convert to `unix_ms` before importing.

### Exact reproduction commands (from repository root)

```bash
# 1. Fetch Binance Spot instrument definitions (no API keys needed)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download and concatenate the 12 monthly 2025 4h archives into ./SOLUSDT-4h-2025.csv (unix_ms timestamps)
python -c "
import io, urllib.request, zipfile
with open('SOLUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='\n') as out:
    out.write('timestamp,open,high,low,close,volume\n')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/SOLUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode().splitlines():
            p = line.split(',')
            ts = int(p[0])
            ts_ms = ts // 1000 if ts > 10**14 else ts
            out.write(f'{ts_ms},{p[1]},{p[2]},{p[3]},{p[4]},{p[5]}\n')
"

# 3. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./SOLUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/SOLUSDT \
  --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 4. Validate the strategy document (standalone and against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/webin-keltner-cci-divergence/strategy.json --catalog ./catalog

# 5. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/webin-keltner-cci-divergence/backtest.json --output ./reports
```

The Engine writes `./reports/webin-keltner-cci-divergence-2025/result.json`. Rerunning reproduces all fills, balances, commissions, drawdown, and performance ratios identically.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Period | `2025-01-01` -> `2025-12-31` | `2,190` 4h bars |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `99,147.87` | `USDT` |
| Net realized PnL | `-852.13` (`-0.85%`) | `USDT` |
| Total commissions paid | `1,244.53` | `USDT` |
| Orders / Fills / Closed positions | `126` / `76` / `38` | count |
| Win rate (Winners / Losers) | `36.8%` (`14` / `24`) | % / count |
| Maximum drawdown | `7,375.14` (`7.36%`) | `USDT` / % |
| Sharpe ratio | `-0.06` | annualized |
| Sortino ratio | `-0.09` | annualized |
| Profit factor | `0.96` | ratio |
| Expectancy per trade | `-22.42` | `USDT` |
| `SOLUSDT` 2025 buy-and-hold reference | `189.31` -> `124.65` (`-34.16%`, max DD `67.80%`) | `USDT` / % |

## Honest assessment and limitations

- Over full-year 2025, Binance Spot `SOLUSDT` fell `-34.16%` (`189.31` -> `124.65 USDT`) with a `67.80%` drawdown. Across `38` closed trades (`126` orders), this strategy generated positive gross PnL (`+392.40 USDT`, `+0.39%`) before Binance Spot's `0.10%` fee schedule (`1,244.53 USDT` total commissions), finishing at `-0.85%` net (`99,147.87 USDT`), profit factor `0.96`, and `7.36%` max drawdown.
- The fee drag (`1,244.53 USDT` vs `-852.13 USDT` net PnL) clearly illustrates why market-order entries and exits face friction on 4h spot mean-reversion; switching entries to post-only limits or scaling out at the Keltner midline are clear next research steps.

## Dataset verification checksums (`SHA-256`)

- Combined normalized CSV `SOLUSDT-4h-2025.csv` (`2190` rows): `7ffe27862d1c31ce5dfc568144979b11b16be73b51ece505c6b787baae3225ad`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
| --- | ---: | --- | --- |
| `SOLUSDT-4h-2025-01.zip` | `186` | `92bb529401e69e17085414e0f556284cd4c55d93d0cd57008f1244919734ff25` | `89dee1566937a91f870274684b947db85f79b4966c5145565ade549431e7876c` |
| `SOLUSDT-4h-2025-02.zip` | `168` | `36e08af65c2edaff16471880a374734de8f5d2fd703dbeceae7aea34b8a8b6e5` | `39be48ba155726ffb44b19dddc06b8172a1c8ea4d54e1d6104e2db87e8301e46` |
| `SOLUSDT-4h-2025-03.zip` | `186` | `ac94fc571f094a00340d0e81c22e3925ee1e10b2e2dbf0112df965632dbc24ca` | `dfee22302363cb9623d63875ed394fc378d90496502c527264d005a4501ec732` |
| `SOLUSDT-4h-2025-04.zip` | `180` | `69aac8ed36155a091e693ba75951a6f9dad775ebcb7192d9d5688dec3d41d5da` | `75a4214a62aa4e8c971f67523cabcb44714b70449a67f0613e7e63bd8dfd2129` |
| `SOLUSDT-4h-2025-05.zip` | `186` | `bb8fa5cecd3e17b6057ecb8b1fc9855f19219ef65a689f78b5f561e08bab2fe8` | `83ae21ccf3f8eb8c6606d599bf3dd22322d55ffcfe6a776facadc9e2d8e055ef` |
| `SOLUSDT-4h-2025-06.zip` | `180` | `2379b087bead6df37ab7b75a4c9fc85f0e471ece5fc3ad33ea2cb0efd63292d6` | `6fc51ad929ba70d7964ba34194312ba45e15cbf9c9fe341a92c1e0438240af86` |
| `SOLUSDT-4h-2025-07.zip` | `186` | `d996ccd4b4b191bb0747924d42c3e4da21345acd2646ae3fee6f0597b9c1a5eb` | `89ee4bb94cff9e4560a5ac64de13c157f6067387c3986deac0512ce468766a21` |
| `SOLUSDT-4h-2025-08.zip` | `186` | `fc93474609a8480c341ce3ffd673025e28a5c8f571fbb17ff2a66d4a9952e7eb` | `fd702e2bcd89534ed4b16e214225343955d9b5dec54bf0d2046bd7ef7bbed8fd` |
| `SOLUSDT-4h-2025-09.zip` | `180` | `4d79bcd5026aaa1fce1ecbb5064f0e49646005217f6fb913646ad73f8231bb8a` | `6db385d51fc80f693b537d8904c9c748280a9c6a530373fd2985a4dfd7c9bd95` |
| `SOLUSDT-4h-2025-10.zip` | `186` | `1a33d4b2422edf8cae3abc0332b81e401a25cbaf5a403f1f87039530dc4316bc` | `483930ec0376c951f73babe850f329fb272195c6d1d950554672d944b8e169cf` |
| `SOLUSDT-4h-2025-11.zip` | `180` | `9938321ab345087058afe3d25ae2612809e0ad8208f620c56b881e0121b92cca` | `0cfe333aa2f549bde38a6161db54c8cee773d8c72ce841529fa1b0232372435f` |
| `SOLUSDT-4h-2025-12.zip` | `186` | `f0fec221869e70e0b49237610006aa91373a63b775f3c7273a4f9cd3ed38fbb2` | `8bcbc685e4060b73fa700cdf6f65890f62a8d07f544ab3a8655b3a319187de3b` |
