# Multi-Timeframe AVAX/BTC Relative-Strength Breakout (`xyzyrai-mtf-avax-btc-rs`)

A compiled C# `Strategy<MtfAvaxBtcRsConfig>` plugin showcasing **multi-instrument, multi-timeframe execution** across **3 simultaneous `CandleSeries`** (`19,710` bars across Binance Spot `AVAXUSDT` 1h, `BTCUSDT` 1h, and `BTCUSDT` 4h) with pure `decimal` relative-strength math, Cash-Spot settlement-aware `StopMarket` lifecycle handling, and two-stage ATR stop ratcheting.

## Strategy Logic

### 1. Three-Series Data Architecture
- **Execution (`AVAXUSDT` 1h):** `bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider` (`8,760` bars)
- **Benchmark (`BTCUSDT` 1h):** `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (`8,760` bars)
- **Macro Regime (`BTCUSDT` 4h):** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider` (`2,190` bars)

### 2. Entry Conditions (Long Spot `AVAXUSDT`, flat & cooldown elapsed)
- **Macro BTC 4h Gate:** `EMA(21) > EMA(55)` AND `BTC 4h Close > Supertrend(10, 3.0)` AND `ADX(14) >= 18`
- **Cross-Asset Relative Strength (24h rolling, pure `decimal`):** `avaxReturn24h > 0` AND `(avaxReturn24h - btcReturn24h) >= +1.5%`
- **Execution Breakout Trigger:** `AVAX 1h Close > DonchianChannel(20, excludeCurrent: true).Upper` AND `MFI(14)` inside `[55, 82]` (avoids chasing parabolic exhaustion)

### 3. Cash-Spot Settlement-Aware Sizing & Risk Management
- **Volatility-Targeted `decimal` Sizing:** Risks `1.5%` of free `USDT` divided by `2.5 * ATR(14)`, capped at `75%` free `USDT` allocation, quantized with `instrument.MakeQuantity(..., roundDown: true)` and checked against `MinQuantity` / `MinNotional`.
- **Two-Stage Cash-Spot Stop Lifecycle:**
  1. Defers initial `StopMarket` placement until the next `OnBar` after entry closes and `AVAX` free balance has settled on the Cash account (preventing `INSUFFICIENT_BALANCE` denials and partial-fill under-protection).
  2. Advances the stop via `ModifyOrder` (only while open and not pending) to breakeven `+ 0.15 * ATR` at `+1.5 * ATR`, then trails at `bestHigh - 2.6 * ATR`.
- **Cancel-Then-Exit Macro/RS Flip Protection:** On BTC 4h breakdown (`Close < Supertrend` AND `EMA(21) < EMA(55)`) or RS collapse (`spread <= -2.0%`), queues exit, cancels the resting stop first, and submits the market sell on the following `OnBar` once `AVAX` unlocks. Followed by a `6`-bar cooldown.

## Verified Backtest Results (`2025-01-01` to `2025-12-31`, Engine `1.0.1`)

- **Engine:** BYTEX Engine `1.0.1` (commit `9a6856b`, `.NET 10.0.405`)
- **Venue & Account:** `BINANCE`, `Cash`, `Netting`, `100,000 USDT` starting balance, `ohlcPath` bar execution
- **Sample:** `19,710` bars (`2025-01-01T00:00:00Z` to `2025-12-31T23:00:00Z`)
- **Total Orders / Fills / Positions:** `64` orders / `63` fills / `31` closed positions (`0` open; `0` `OrderDenied` warnings)
- **Win Rate:** `32.26%` (`10` winners, `21` losers)
- **Ending Balance:** `92,112.16 USDT` (`-7,887.84 USDT` / `-7.89%` net of `2,899.52 USDT` commissions)
- **Risk Metrics:** Max drawdown `12,547.17 USDT` (`12.44%`), Profit Factor `0.53`, Sharpe `-0.86`, Sortino `-1.28`, Expectancy `-254.45 USDT`
- **Bounded Fills / Faults:** `1` bar-volume-bounded fill, `0` faulted strategies
- **Bear-Market Context:** Over the same 2025 window, `AVAXUSDT` spot fell from `36.21 USDT` (`2025-01-01T00:00Z` close) to `12.32 USDT` (`2025-12-31T23:00Z` close), a `-65.98%` buy-and-hold drawdown; macro BTC gating and trailing stops limited strategy loss to `-7.89%` (`12.44%` max drawdown).

## Source Dataset & Provenance (`data.binance.vision`)

All three normalized CSVs derive from official 2025 Binance Spot monthly kline archives (`https://data.binance.vision/data/spot/monthly/klines/`):

- **`AVAXUSDT-1h-2025.csv`** (`8,760` rows, SHA-256 `3a5b8928bbe42cebf6343c98d789f15a9fe7ef82f3c48f5f5fa189d7b28df5f2`)
- **`BTCUSDT-1h-2025.csv`** (`8,760` rows, SHA-256 `f0de270631a1325f041eaad3ba86fcc849ea043b61f0ebe79125f414b63e2988`)
- **`BTCUSDT-4h-2025.csv`** (`2,190` rows, SHA-256 `5bac19e30d8d176b3b78668cc8758f5aa1f6805320cf6f5e658aa350a4e4dd3b`)

### `AVAXUSDT-1h-2025` Monthly Archives
| Month | Bars | ZIP SHA-256 | CSV SHA-256 |
|---|---:|---|---|
| 2025-01 | 744 | `a12e4aca1acd2cbb93238c85054a39d6a96f3bced3da317a6011dd29a05b682c` | `2c2089687c65051f8262a7ab56ad52e209cf68f479359e09753e251bd489eeeb` |
| 2025-02 | 672 | `055267d5154cae2c387f47f64f82135a51ae42bda0c4bb198a4446371d19c811` | `424a45870853d643ae56f94d8f2f1ee42c9e3fc2c4e44a3b0f2f0cd973e066bf` |
| 2025-03 | 744 | `541301af9dc0487779691ce7ae79be21fcf60aad793b32d0a1fd822b670152a4` | `ea517d7de02e3a4606da5797f48c8ac99667d5f4da243f45984dcf7eda477d38` |
| 2025-04 | 720 | `9df45f1b5b42c53302b7eb3394bbe1a7f9a992d0e91e6c78870eb63c3a0e93db` | `9ccff7ec282b26133d75b4495b83a29f10f9f4714e3a32ab4dbdac45fe5e59db` |
| 2025-05 | 744 | `eda629638093ea6a6e5b719ff650624976773a72962309d903fa459db9695d84` | `fbcadbe4ebca4a7ab6bc41c06d87e146288c09bbf30a88850433f2ef40bbfa51` |
| 2025-06 | 720 | `8e40811059d938c5712025a8b4da934a547e30d2321ca7798741167c54f39505` | `47a080c8d6d255acae50ce720494bf8300a4d3e1e1570f3d176ff1ec0b3b7923` |
| 2025-07 | 744 | `418fee86ca2982601ea984410ae704dae45be9996f1d62d2a08956c0f373cdbd` | `f2f91d24e1ecf9ba139a4a3523dd54b4e5688f0a6acb839fe359ba91cbaf0b81` |
| 2025-08 | 744 | `62ec1683dcf0547aec1c8783b8a487691b63514b60fc1ea6887cf80e12c59c4f` | `abe2745ffd696fa95875d40ca98871e12cc9354f460e60fa19dd350dd1071a7c` |
| 2025-09 | 720 | `6f9fa62b8c64dff5a53ca7dfd89279dab579d77628131584a408d361a4ccb507` | `cfa5b3a767ba0c1d1d2f591e8a6bfac730788c754d94a0f79b91db26671c5c42` |
| 2025-10 | 744 | `43157d188aa8b4e9256e57e726fa6392281d96e887d1953a2d4be3e6ba32cb31` | `948c54ab2565f1065d8bb792c997c2672382dcc5895e58b1e036d7de19616b1b` |
| 2025-11 | 720 | `c7ae344aa41e5b34b56ea5fab523a5e6e7215c414fc5fa4a4e539f34ee8725cb` | `434eb22c32009a6ad836e0b0676ed642e6c5b389c27a928b18aa2aa42d2015f8` |
| 2025-12 | 744 | `ac6fe1099f55e662a3f397c5a648bd1d4bed64912b87d008f5298edfb938a8de` | `2400764a13f7a9f988cbab478e38193e9c4400c16de4267dba561927474fcbe5` |

### `BTCUSDT-1h-2025` Monthly Archives
| Month | Bars | ZIP SHA-256 | CSV SHA-256 |
|---|---:|---|---|
| 2025-01 | 744 | `e7f2aaa5396a8062a57ab29ce9fab2d76b2c84ec58815d4ab7b3fe16f78c7118` | `f1ee8c428f216f627ebbd244ff36a72fa3de609a6717c79c0a3b8584990bdab1` |
| 2025-02 | 672 | `7420f55c93f61d7e734fc9d2507c7f2fcb5eaf48112277cecd241d4e1dbf3bd5` | `398de0c1a3f19bf936ff98014e0b003a9ebac3ac506d0123fe239236ba86dd85` |
| 2025-03 | 744 | `b5ae8bb57e5e526c2050c9f8229b723871a5af47d80c53453abf61847a5f3aa6` | `c7df92cbf522a39146f46e3517b5e29a083c15e2e69549baa690989ddcc4aa92` |
| 2025-04 | 720 | `bbec48ed5f7b603bbceff943ad0dccd3c29cae6d14161bcd2eabc9f762ff0a35` | `b9e3e4e6c3e898dc6772eeae5555a0fa7b8bf4a724a33a2bedd9fa3fb4bd89bd` |
| 2025-05 | 744 | `da6213bf4c57ea60faed3ef1f6a0ecb87f22ca7a3a67614604cf44d2d6b265fe` | `4afd5d44b7f26d7696bbf715bba99affb60dbc46bbfdbd220fc7ce3da149f897` |
| 2025-06 | 720 | `d0760943538f48032dd066401e53f46bbf4868e6545929678e23bcdee032a5e8` | `f8165ea0773ad50cec5683c8d60f78ed1453df8ed0dbed1e34337746a7e9f4ab` |
| 2025-07 | 744 | `487738ee596380eaad32a2a93c75d17e1ebdd165a9b544c0e44be36079f5c02e` | `124b7f5a138ed01bbfe9880b0c8c4cce9cc042aa3930722e0d58f7cb7406c0d2` |
| 2025-08 | 744 | `a99ec5bac64333fb521b2ab1bac5e8387eede6413cc7841656a02be95613c64f` | `1baf4c2161abf5945606af96eaefdc7ff0103cf7adb135892661b7fc2f694a91` |
| 2025-09 | 720 | `b0ad5b54097f6adb440d07204fd215dae9b224fb73569fd4309a55c9234d46b3` | `a34b5099289ad452bd6eae39df253ac81d427daca85d1ee231ddff5f0ad72e8b` |
| 2025-10 | 744 | `5426b1b48905963d50e11d1243910b5fa05a89c9a2003bcd5082561d352a2123` | `fe3ba342a2c5b9a193cadcd829a75360df73fb286a5e3bc9b2fa80c4f07e7f65` |
| 2025-11 | 720 | `1f28f02e33e1f19e5163cd45b67c07b3b75870e78dbbf9f861d1348ca372d942` | `3fd3e8ee5f44cc84471a1e9f0282ede3f35b37b9734c4137abd9b6575a3c4b5c` |
| 2025-12 | 744 | `d546c6e44b443e34cef5122043c5cdd3b9c76980e23cc408dafd9f6f76d65c05` | `5a7702665e3a87c3eade6decba1227568658c9afe476b2f0654f9eb1b5b23c77` |

### `BTCUSDT-4h-2025` Monthly Archives
| Month | Bars | ZIP SHA-256 | CSV SHA-256 |
|---|---:|---|---|
| 2025-01 | 186 | `a410122c029a07931b639bcd96a304ea81904ab4dfcf2d88c016158190102520` | `502757e83b79e640ac26111150ed0a61719c4acf991317c38bd4543affa0cfe9` |
| 2025-02 | 168 | `e6454bd1819f944bb05571ec8cc7bc92e8b6ff996c83f5642f3c8e044784f6a5` | `69354d1bffb89b521b3f2f1200057f1203127b5bf864511a9d302e3f6ed58add` |
| 2025-03 | 186 | `3d6d47445370c9d502745795e71e6afffcfba828b7f86cf29124f35c53386b4d` | `393682c7de94474d11cb68722c19503d472ea84f7491288b58d7639183e7f24d` |
| 2025-04 | 180 | `9f6e855ddc56c08ccac71d78013d0266bccac0fa90344390b14d0f39eb213c4d` | `39f76d0719ab15770dc2977d5594d8314aee8ed0775a220476f2990de6114177` |
| 2025-05 | 186 | `06fac0288f73445a2a4712d0e894faf9e8b4432c1cd78784cd0029d42ad9db1d` | `1d431023196978192a40ff1b3ce30f199bfeba3cdf45fa40f6ddb131e8b1dce4` |
| 2025-06 | 180 | `5cab49faa1bac414ebecdd05b205f0a83e166232bef1f188f705922b5cce215b` | `40dc83f5447c8a08594a0e7d9ab0cdad06e2e478c4bf015a8dccddc4a7387464` |
| 2025-07 | 186 | `33a477526f329218c72970ddf962b2b003e9412f04d9d2721e750491672cf36e` | `d1dae28d7623d52f0b12331a77e742725d537ece71f7f90e37c261037cf938ef` |
| 2025-08 | 186 | `4b0ba1c3f774ae5ba147275f69df1ee6f81f8389072172a0b94e9a02d37f766f` | `c3530cda3b4a57832d94bf8135cb7441a69f16532ff692f635366ff9e6621e98` |
| 2025-09 | 180 | `4f54ff411513e4592b96b96969df40a087a827f526dddb2df3a58fd30dd7d7a4` | `8c8ba8b1a1c0832471bc6a56de1a1e259ef788a985e2467f1c2ec435ba113075` |
| 2025-10 | 186 | `52fa43b08d5a311b58b08392e6eae3f47307735d47f674c4adffa668d7435be6` | `0022f16fe6d9f8fe923dbe01b53c7d11dcb20216972ab1dc146435657b93a478` |
| 2025-11 | 180 | `8849aa7650fd23404eca0e4c94c4b35f9ec0cfc021d57343894fa3278a3dd924` | `b4cb997a2a0667448958973800c82d7d5dddd95c48a65f4f9a75e9823ea2b563` |
| 2025-12 | 186 | `82cee38a000ec6ef86f5f3bfda696ba5699f9872113dc2d38f387a266ab3b8fd` | `2cf75674111cc705b088a5d59ea14171ac4a72876a2d293b1a93f40ed88e0497` |

## Reproducing Locally

```bash
# 1. Build the strategy plugin assembly and run unit/determinism tests
dotnet build examples/community/xyzyrai-mtf-avax-btc-rs/XyzyraiMtfAvaxBtcRs.csproj -c Release
dotnet test examples/community/xyzyrai-mtf-avax-btc-rs/Tests/XyzyraiMtfAvaxBtcRs.Tests.csproj -c Release

# 2. Fetch Binance Spot metadata and import all 3 candle series into ./catalog
dotnet run --project src/Bytex.Cli -c Release -- catalog fetch-instruments --venue BINANCE --instrument-type Spot -p ./catalog --quote USDT
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv -p ./catalog -k bars -i "bx-market:v2/BINANCE/AVAXUSDT" --candle-series "bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider" -f path/to/AVAXUSDT-1h-2025.csv --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv -p ./catalog -k bars -i "bx-market:v2/BINANCE/BTCUSDT" --candle-series "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider" -f path/to/BTCUSDT-1h-2025.csv --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv -p ./catalog -k bars -i "bx-market:v2/BINANCE/BTCUSDT" --candle-series "bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider" -f path/to/BTCUSDT-4h-2025.csv --timestamp-format unix_ms

# 3. Copy the compiled plugin assembly and execute backtest
mkdir -p ./plugins
cp examples/community/xyzyrai-mtf-avax-btc-rs/bin/Release/net10.0/XyzyraiMtfAvaxBtcRs.dll ./plugins/
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest \
  --config examples/community/xyzyrai-mtf-avax-btc-rs/backtest.json --output ./reports
```
