# Volatility-Targeted Asymmetric Donchian Trend (C# Plugin Strategy — `BNBUSDT` 4h)

A compiled C# BYTEX plugin strategy (`IPlugin` + `Strategy<VolTargetDonchianTrendConfig>`) implementing exact-decimal volatility-targeted position sizing and a two-stage adaptive Chandelier trailing exit for Binance Spot `BNBUSDT` on 4-hour candles.

## Why compiled C#

1. **Exact-decimal volatility-targeted sizing:** Computes `riskSizedQty = (freeQuote * RiskPerTradeFraction) / (InitialStopAtr * ATR(14))`, caps exposure at `MaxPositionFraction` of free quote balance, and floors to the instrument's `SizeIncrement` using pure `decimal` arithmetic (zero `double`/`float` anywhere in pricing, sizing, or risk state).
2. **Two-stage adaptive Chandelier exit:** Tracks `highestCloseSinceEntry` in strategy state and trails a dynamic stop at `highestCloseSinceEntry - (3.0 x ATR(14))` initially, tightening automatically to `highestCloseSinceEntry - (2.0 x ATR(14))` once unrealized profit reaches `+1.5 R` to lock in asymmetric trend gains while still letting early breakouts breathe.

## Strategy rules

- **Market & timeframe:** Binance Spot `BNBUSDT` (`bx-market:v2/BINANCE/BNBUSDT`), `4h` bars (`bx-candle:v2/BINANCE/BNBUSDT/hour/4/last/provider`).
- **Entry (long-only when flat and loss cooldown expired):**
  - Breakout: `close > DonchianChannel(20, excludeCurrent: true).Upper`
  - Macro trend alignment: `close > EMA(100)`
  - Directional strength: `ADX(14) >= 18` and `+DI > -DI`
- **Position sizing:** `1.5%` account risk to the `3.0 x ATR(14)` initial stop, capped at `50%` of free `USDT` balance, rounded down to `SizeIncrement`.
- **Exits:** Closes the full position on bar close when either:
  - `close <= activeStopPrice` (monotonically ratcheted Chandelier stop, tightening from `3.0 x ATR` to `2.0 x ATR` at `+1.5 R`), or
  - `close < DonchianChannel(10, excludeCurrent: true).Lower` (asymmetric Turtle-style channel exit).
- **Risk discipline:** `4`-bar post-loss cooldown (`LossCooldownBars = 4`) before evaluating new entries.

## Build, load, and reproduce (from repository root)

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Data source:** Public Binance Vision monthly `BNBUSDT` 4h kline archives (`2025-01` through `2025-12`, `2,190` closed bars, no API key required). 2025 archives store `open_time` in microseconds (`16` digits); divide by `1000` to convert to `unix_ms`.

```bash
# 1. Build the C# strategy plugin assembly and place it in ./plugins/vol-target-trend/
dotnet build examples/community/webin-vol-target-trend/WebinVolTargetTrend.csproj -c Release
mkdir -p ./plugins/vol-target-trend
cp examples/community/webin-vol-target-trend/bin/Release/net10.0/WebinVolTargetTrend.dll ./plugins/vol-target-trend/

# 2. Fetch Binance Spot instrument definitions (no API keys needed)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 3. Download and normalize the 12 monthly 2025 BNBUSDT 4h archives into ./BNBUSDT-4h-2025.csv
python -c "
import io, urllib.request, zipfile
with open('BNBUSDT-4h-2025.csv', 'w', encoding='utf-8', newline='\n') as out:
    out.write('timestamp,open,high,low,close,volume\n')
    for m in range(1, 13):
        url = f'https://data.binance.vision/data/spot/monthly/klines/BNBUSDT/4h/BNBUSDT-4h-2025-{m:02d}.zip'
        zf = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url).read()))
        for line in zf.read(zf.namelist()[0]).decode().splitlines():
            p = line.split(',')
            ts = int(p[0])
            ts_ms = ts // 1000 if ts > 10**14 else ts
            out.write(f'{ts_ms},{p[1]},{p[2]},{p[3]},{p[4]},{p[5]}\n')
"

# 4. Import the 2,190 bars into the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./BNBUSDT-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BNBUSDT \
  --candle-series bx-candle:v2/BINANCE/BNBUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 5. Run the deterministic backtest with --plugins ./plugins
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/webin-vol-target-trend/backtest.json --output ./reports
```

The Engine writes `./reports/webin-vol-target-trend-2025/result.json`. Rerunning reproduces every fill, balance, commission, and statistic identically.

## Reported figures (`result.json`)

| Metric | Value | Units |
| --- | ---: | --- |
| Period | `2025-01-01` -> `2025-12-31` | `2,190` 4h bars (`0.197s` runtime) |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `110,258.24` | `USDT` |
| Net realized PnL | `+10,258.24` (`+10.26%`) | `USDT` |
| Total commissions paid (`0.10%` spot) | `1,668.91` | `USDT` |
| Orders / Fills / Closed positions | `42` / `42` / `21` | count |
| Win rate (Winners / Losers) | `42.9%` (`9` / `12`) | % / count |
| Average winner / Average loser | `+2,372.21` / `-924.31` | `USDT` (`2.57x` payoff ratio) |
| Maximum drawdown | `8,481.52` (`7.19%`) | `USDT` / % |
| Sharpe / Sortino ratio | `0.89` / `1.57` | annualized |
| Profit factor | `1.92` | ratio |
| Expectancy per trade | `+488.49` | `USDT` |
| `BNBUSDT` 2025 buy-and-hold reference | `702.31` -> `864.30` (`+23.07%`, max DD `42.49%`) | `USDT` / % |

## Honest assessment and limitations

- Over 2025, `BNBUSDT` gained `+23.07%` on buy-and-hold while suffering a `42.49%` drawdown. With a `50%` maximum equity cap, this volatility-targeted trend follower captured `+10.26%` net after `1,668.91 USDT` in commissions at `7.19%` maximum drawdown (`5.9x` lower peak-to-trough drawdown, `1.92` profit factor, `1.57` Sortino ratio).
- Exits are evaluated on 4h bar closes rather than resting stop-market orders on the venue book, so an abrupt intra-bar flash crash can fill worse than the theoretical Chandelier stop level; attaching a hard catastrophe stop order at the venue is recommended for live deployment.
- A single calendar year (`21` closed trades) is insufficient to prove a durable statistical edge; multi-year and multi-asset walk-forward validation is needed before live capital allocation.

## Dataset verification checksums (`SHA-256`)

- Combined normalized CSV `BNBUSDT-4h-2025.csv` (`2190` rows): `2ca02e182719f851964ed24cc6707a5b8a5ef75aafd9881528a3bd8f4e81e929`

| Archive | Rows | Archive SHA-256 | Extracted CSV SHA-256 |
| --- | ---: | --- | --- |
| `BNBUSDT-4h-2025-01.zip` | `186` | `84eaa34d91f004f3388c65a5bd5494557d9c98be949e63071e3a31d04eb228d8` | `d4ee8c8d686a90178a9692c4ff9c2e2688bfe45404d53736272566acfb529032` |
| `BNBUSDT-4h-2025-02.zip` | `168` | `e4437892fe8c8b518d6ef5132a7ade89c847927ff81c72b13dfb6d27c69753d2` | `89652495cf99296b627f13e661853541ba00b9f60b9d420f9e97065a0e761962` |
| `BNBUSDT-4h-2025-03.zip` | `186` | `7749ff09797fd8b395665a7daf80d85a786d0b34ed3e7c273cf9d378356ec77d` | `b93460062515af9699981629b850648b7a610ab9639d59b77ae66f437625607a` |
| `BNBUSDT-4h-2025-04.zip` | `180` | `eda9c786b41d69d6ec8ac40a8c1a8a262f39b77a8f0f969c130f096df971b60a` | `f41da3664453c33d0609d1b0d7c82d7995e41232eea9e3738f67a6673779064c` |
| `BNBUSDT-4h-2025-05.zip` | `186` | `7009574ef5193e2f7b97a85f4447f3aa206c4efbd594696c948b18da47e0fcc5` | `2b99a0c3f7aa902a54ad09df774ff93880725cfcce23a940048ddc77250f92d8` |
| `BNBUSDT-4h-2025-06.zip` | `180` | `0a0e666f3fb1f8f785482e03b6401298dc412580ec2c5a4b0526bf106e8baa90` | `8cdef1fe26e6a04a6fd23e62f957ef0b0eb7260986c800cf397ef39901c7abb0` |
| `BNBUSDT-4h-2025-07.zip` | `186` | `b954bf2d99bb97b6a3f640b2df0ab098df1a14557c959407343cb036eb597dfc` | `cdab1d77ba926dd7c1d0b2d7e03efa11f44a7fce8c087e44c4620ff0cae3bce7` |
| `BNBUSDT-4h-2025-08.zip` | `186` | `500a74b88560fc91cef1ee8eaaefae898266453e7efa3eb60803e1b67dbf1b63` | `577af533fc6ae5f693c81b7f4e6ab68eacde125315b40beb1c91622da41f4072` |
| `BNBUSDT-4h-2025-09.zip` | `180` | `251eff80439940862846382bfe686e65e8e5e05bf7b2e35171bea607a3c68c6a` | `2830661d03d89237aa2bcd17e35b03590b038c1de41f38172f772a6d1dc7f9af` |
| `BNBUSDT-4h-2025-10.zip` | `186` | `dc666e4a98f91a59c5c8fa354e9d3b00b7c4f1e46290ce6a7a5dc92910fded18` | `6eb5b77a8830178125f1f8b5cb7bd3c412be6b6a50c674c12e1d7b2102ff12fa` |
| `BNBUSDT-4h-2025-11.zip` | `180` | `0bdde930cef70566ed6136517f01d0fb2507e351c47859f2fb69e36ffee57188` | `5e479a5a5ae36373afcb603b284f3cf7ee36d536f48baf92a17c9f7331cfdb02` |
| `BNBUSDT-4h-2025-12.zip` | `186` | `e9dcedb4ee2b03782c40080acf2c368ebcacac697d47d7a5675af0c841056e80` | `d404a39f673a73b6975c6a865065f47b627a2ff8d43ae9a7406724489212225b` |
