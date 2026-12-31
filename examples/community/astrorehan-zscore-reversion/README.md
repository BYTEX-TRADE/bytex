# Z-Score Band-to-Band Mean Reversion (`astrorehan-zscore-reversion`)

Three-phase statistical mean-reversion strategy for spot `BTCUSDT` on 4-hour candles, implemented as a BYTEX v2 strategy document (`strategy.json`).

## Trading Idea & Edge Hypothesis

Large-cap spot crypto markets frequently experience forced-liquidation flushes on 4-hour timeframes where price temporarily overshoots 2+ standard deviations below its rolling mean on heavy selling volume. Blindly buying every red candle catches falling knives during structural selloffs, while targeting only a tiny bounce loses most of the edge to 0.10% spot commissions.

This strategy separates **capitulation detection**, **rebound confirmation**, and **staged band-to-band exit management**:

1. **Detect genuine statistical capitulation** using a 50-bar close Z-score (`ind.zscore <= -2.4`) confirmed by both price momentum (`ind.rsi <= 30`) and volume-weighted selling pressure (`ind.mfi <= 30`).
2. **Wait for buyer confirmation before entering** rather than catching a falling knife: once armed, the strategy waits up to 12 bars (48 hours) for a bullish candle (`close > open`) that closes back inside the lower 20-period, 2σ Bollinger Band (`close > bb:lower`) while still below the Bollinger mean (`close < bb:middle`). If no rebound materializes within the timeout window, the setup disarms automatically.
3. **Scale risk inversely with volatility and harvest the full band-to-band reversion**: position size risks `1.0%` of free quote balance to a `2.5 × ATR(14)` stop, capped at `50%` of free balance. At mean reversion (`close >= bb:middle`), `act.scaleOut` locks in profit on `40%` of the position; `risk.exit` automatically resizes the resting protective orders, shifts the stop to `entry + 0.25%` once `+1.0R` is reached (covering round-trip commissions), and leaves the remaining `60%` to target the upper Bollinger Band (`bb:upper`) or exit at the `42`-bar (7-day) time stop.

## Market & Timeframe

- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT` (Binance Spot, cash account, netting OMS)
- **Candle series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider` (4-hour last-price bars)
- **Evaluation mode:** `barClose` (evaluated once per closed 4-hour bar)
- **Backtest period:** `2025-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (Full Year 2025, 2,190 closed 4-hour bars)

## Strategy Architecture

### Phases & Transitions

| Phase | Role | Active Nodes | Transitions Out |
| --- | --- | --- | --- |
| `scan` *(initial)* | Wait for statistical capitulation | `zOversold`, `rsiLow`, `mfiLow`, `flushSetup` | `flushSetup:out` → `armed` |
| `armed` | Wait for confirmed rebound inside lower band | `armTimeout`, `bullBar`, `insideLower`, `belowMid`, `reboundSignal`, `entryGate` | `buy:filled` → `manage`<br>`armTimeout:tick` → `scan`<br>`buy:rejected` → `scan` |
| `manage` | Take partial profit at mean while `risk.exit` manages stop, target, trail, and time stop | `reachedMean`, `scaleOnce` | `protect:closed` → `scan` |

Global nodes outside phases (`bars`, indicators `zscore`/`bb`/`rsi`/`mfi`/`atr`, arithmetic stop calculation `stopDist`/`stopPrice`, circuit breakers `cooldown`/`dailyLoss`/`riskOk`, and execution/risk nodes `buy`/`protect`/`scaleOut`) stay continuously warm and event-aware across all phases.

### Entry Conditions

1. **Setup (`scan` → `armed`):**
   - `ind.zscore(bars:close, period=50) <= -2.4`
   - `ind.rsi(period=14) <= 30`
   - `ind.mfi(period=14) <= 30`
2. **Trigger (`armed` → `buy:trigger`):**
   - Bullish close: `bars:close > bars:open`
   - Lower-band reclaim: `bars:close > bb:lower` (Bollinger 20 × 2.0)
   - Still below mean: `bars:close < bb:middle`
   - Gated by `flow.gate` (`entryGate`) requiring both risk circuit breakers to pass (`cooldown:ok` and `dailyLoss:ok`)
   - Disarms back to `scan` if no rebound triggers within `12` bars (`48` hours) via `flow.timer` (`armTimeout`).

### Position Sizing & Risk Rules

- **Stop calculation (`ind.math`):** `stopPrice = bars:close - 2.5 × ATR(14)`, wired identically to both `buy:stop` and `protect:stopLevel` so sizing risk matches the actual stop order exactly.
- **Sizing (`act.order`):** `mode: "riskPercent"`, `value: "1.0"` (risk `1.0%` of free USDT balance from entry to `stopPrice`), bounded by `maxPercentOfBalance: "50"` (never allocates more than `50%` of free quote balance even during compressed-ATR regimes), `onlyWhenFlat: true`.
- **Circuit breakers:**
  - `risk.cooldown`: pauses new entries for `8` bars (`32` hours) after any losing position closes (`afterAnyClose: false`).
  - `risk.dailyLoss`: halts new entries for the remainder of the UTC day if realized loss reaches `3.0%` of free balance (`unit: "percentOfBalance"`).
- **Exit rules (`risk.exit` + `act.scaleOut`):**
  - **Initial stop:** resting reduce-only `StopMarket` sell at `stopPrice` (`2.5 × ATR(14)` below entry).
  - **Partial profit (`act.scaleOut`):** sells `40%` of the open position once per trade (`cond.once`, reset on phase entry) when a bar closes at or above `bb:middle`; `risk.exit` automatically resizes the remaining resting stop and target orders.
  - **Breakeven lock-in trail:** once unrealized profit reaches `+1.0R`, moves the stop to `entry + 0.25%` (locking in net profit above the `0.20%` round-trip fee).
  - **Final profit target:** resting reduce-only `Limit` sell at `bb:upper` (sampled at entry).
  - **Time stop:** flattens any still-open position after `42` bars (`7` days).

## Reproducing the Run

### Engine Revision

- **Commit SHA:** `a0e400c3438e29dd0839bca6b081491c097606b2` (BYTEX `0.11.0`, `main`)

### Dataset Acquisition (Binance Public Historical Archive)

All market data is public, free, and downloaded directly from Binance Vision (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`) covering Full Year 2025 (`2025-01` through `2025-12`, 2,190 closed 4-hour bars, microsecond timestamps `unix_us`).

Run from the repository root:

```sh
# 1. Fetch Binance Spot USDT instrument metadata into ./catalog
#    (If api.binance.com is geo-restricted in your region, add: --base-url https://data-api.binance.vision)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

# 2. Download, extract, and import the 12 monthly 2025 BTCUSDT 4h kline archives
mkdir -p ./tmp-btcusdt-4h
for m in 2025-01 2025-02 2025-03 2025-04 2025-05 2025-06 2025-07 2025-08 2025-09 2025-10 2025-11 2025-12; do
  curl -fsSL "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-${m}.zip" \
    -o "./tmp-btcusdt-4h/BTCUSDT-4h-${m}.zip"
  unzip -oq "./tmp-btcusdt-4h/BTCUSDT-4h-${m}.zip" -d ./tmp-btcusdt-4h
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./catalog \
    --file "./tmp-btcusdt-4h/BTCUSDT-4h-${m}.csv" \
    --kind bars \
    --instrument bx-market:v2/BINANCE/BTCUSDT \
    --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
    --timestamp-format unix_us \
    --no-header \
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
done

# 3. Consolidate into a single ordered Parquet file and verify integrity
dotnet run --project src/Bytex.Cli -- catalog consolidate --path ./catalog
dotnet run --project src/Bytex.Cli -- catalog info --path ./catalog
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

#### Dataset SHA-256 Checksums

| File | Archive (`.zip`) SHA-256 | Extracted (`.csv`) SHA-256 |
| --- | --- | --- |
| `BTCUSDT-4h-2025-01` | `a410122c029a07931b639bcd96a304ea81904ab4dfcf2d88c016158190102520` | `502757e83b79e640ac26111150ed0a61719c4acf991317c38bd4543affa0cfe9` |
| `BTCUSDT-4h-2025-02` | `e6454bd1819f944bb05571ec8cc7bc92e8b6ff996c83f5642f3c8e044784f6a5` | `69354d1bffb89b521b3f2f1200057f1203127b5bf864511a9d302e3f6ed58add` |
| `BTCUSDT-4h-2025-03` | `3d6d47445370c9d502745795e71e6afffcfba828b7f86cf29124f35c53386b4d` | `393682c7de94474d11cb68722c19503d472ea84f7491288b58d7639183e7f24d` |
| `BTCUSDT-4h-2025-04` | `9f6e855ddc56c08ccac71d78013d0266bccac0fa90344390b14d0f39eb213c4d` | `39f76d0719ab15770dc2977d5594d8314aee8ed0775a220476f2990de6114177` |
| `BTCUSDT-4h-2025-05` | `06fac0288f73445a2a4712d0e894faf9e8b4432c1cd78784cd0029d42ad9db1d` | `1d431023196978192a40ff1b3ce30f199bfeba3cdf45fa40f6ddb131e8b1dce4` |
| `BTCUSDT-4h-2025-06` | `5cab49faa1bac414ebecdd05b205f0a83e166232bef1f188f705922b5cce215b` | `40dc83f5447c8a08594a0e7d9ab0cdad06e2e478c4bf015a8dccddc4a7387464` |
| `BTCUSDT-4h-2025-07` | `33a477526f329218c72970ddf962b2b003e9412f04d9d2721e750491672cf36e` | `d1dae28d7623d52f0b12331a77e742725d537ece71f7f90e37c261037cf938ef` |
| `BTCUSDT-4h-2025-08` | `4b0ba1c3f774ae5ba147275f69df1ee6f81f8389072172a0b94e9a02d37f766f` | `c3530cda3b4a57832d94bf8135cb7441a69f16532ff692f635366ff9e6621e98` |
| `BTCUSDT-4h-2025-09` | `4f54ff411513e4592b96b96969df40a087a827f526dddb2df3a58fd30dd7d7a4` | `8c8ba8b1a1c0832471bc6a56de1a1e259ef788a985e2467f1c2ec435ba113075` |
| `BTCUSDT-4h-2025-10` | `52fa43b08d5a311b58b08392e6eae3f47307735d47f674c4adffa668d7435be6` | `0022f16fe6d9f8fe923dbe01b53c7d11dcb20216972ab1dc146435657b93a478` |
| `BTCUSDT-4h-2025-11` | `8849aa7650fd23404eca0e4c94c4b35f9ec0cfc021d57343894fa3278a3dd924` | `b4cb997a2a0667448958973800c82d7d5dddd95c48a65f4f9a75e9823ea2b563` |
| `BTCUSDT-4h-2025-12` | `82cee38a000ec6ef86f5f3bfda696ba5699f9872113dc2d38f387a266ab3b8fd` | `2cf75674111cc705b088a5d59ea14171ac4a72876a2d293b1a93f40ed88e0497` |

### Validate & Run Backtest

From the repository root:

```sh
# Validate structure and semantics (standalone)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/astrorehan-zscore-reversion/strategy.json

# Validate against the local catalog (instrument, precision, and data coverage)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/astrorehan-zscore-reversion/strategy.json \
  --catalog ./catalog

# Run the backtest (writes ./reports/astrorehan-zscore-reversion-2025/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/astrorehan-zscore-reversion/backtest.json \
  --output ./reports
```

## Backtest Configuration Assumptions

- **Starting balances:** `100,000.00 USDT` (`0.00 BTC`)
- **Account / OMS:** `cash` / `netting` on venue `BINANCE`
- **Fee model:** flat `0.10%` (`percent`, `rate: 0.001`) per fill (standard Binance VIP-0 spot taker fee applied conservatively to both market and limit fills)
- **Fill model:** `barExecution: "ohlcPath"`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`
- **OHLC ordering sensitivity:** Re-running with `barExecution: "highFirst"` and `barExecution: "lowFirst"` produces identical ending balances (`105,152.66 USDT`), orders (`63`), positions (`15`), and max drawdown (`2,095.98 USDT`), confirming no intra-bar stop-vs-target ambiguity.

## Summary Results (`result.json`)

| Metric | Value | Units / Currency |
| --- | ---: | --- |
| Backtest Window | `2025-01-01 00:00` → `2025-12-31 20:00` | UTC (2,190 × 4h bars) |
| Total Orders | `63` | orders |
| Total Fills | `43` | fills |
| Positions (Closed / Open) | `15` (`15` / `0`) | long spot positions |
| Win Rate | `73.33%` (`11` winners / `4` losers) | % of closed positions |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `105,152.66` | USDT (`0.00` BTC) |
| Net Realized PnL | `+5,152.66` (`+5.15%`) | USDT (%) |
| Total Commissions Paid | `797.59` | USDT |
| Max Drawdown | `2,095.98` (`1.98%`) | USDT (% of peak equity) |
| Sharpe Ratio | `1.12` | annualized |
| Sortino Ratio | `1.90` | annualized |
| Profit Factor | `2.61` | gross profit / gross loss |
| Expectancy | `+343.51` | USDT per position |
| Average Winner / Loser | `+759.14` / `-799.46` | USDT |
| Largest Winner / Loser | `+1,531.29` / `-1,091.84` | USDT |
| Average Holding Duration | `4d 14h 56m` (`399,360` s) | wall time |

*Benchmark context:* Over the identical 2,190 4-hour bars in 2025, `BTCUSDT` opened at `93,576.00 USDT`, peaked at `126,199.63 USDT`, and closed at `87,648.22 USDT` (`-6.33%` spot return, `36.13%` peak-to-trough max drawdown).
