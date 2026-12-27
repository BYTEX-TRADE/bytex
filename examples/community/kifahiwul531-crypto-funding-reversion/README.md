# Perpetual Funding-Rate Extremes Reversion (`FundingRateReversion`)

A compiled C# BYTEX plugin strategy that fades one-sided leveraged crowding on USDT-margined crypto perpetual swaps. It subscribes to both **1-hour OHLCV bars** and **8-hour perpetual funding-rate settlements** (`dataKind: "funding"`), entering counter-crowding mean-reversion trades only when funding reaches a statistical extreme, price is stretched away from local equilibrium, momentum shows bar-level exhaustion, and the market is not in a runaway directional trend.

All signal calculations, rolling statistics, Newton-Raphson square roots, ATR stops, and volatility-adjusted position sizing are implemented in exact `decimal` arithmetic (no `double`/`float` on prices, quantities, balances, or funding rates).

## Market and Data

- **Venue / Instrument:** `bx-market:v2/BINANCE/BTCUSDT-PERP` (`CryptoPerpetual`, `InstrumentClass.Swap`, USDT-settled, 0.1 USDT price increment, 0.001 BTC size increment, 5% initial margin, 2.5% maintenance margin, 2 bps maker / 5 bps taker fee).
- **Primary Streams:**
  1. `bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/1/last/provider` — 8,760 hourly candles (`2025-01-01T01:00:00Z` to `2026-01-01T00:00:00Z`).
  2. `funding` for `bx-market:v2/BINANCE/BTCUSDT-PERP` — 1,095 realized 8-hour funding settlements (`2025-01-01T00:00:00Z` to `2025-12-31T16:00:00Z`, min `-0.0122%`, max `+0.0100%`).
- **Dataset Provenance:** Official public Binance USDT-M Futures monthly archives from `https://data.binance.vision/data/futures/um/monthly/` for calendar year 2025 (12 monthly 1h kline ZIPs and 12 monthly funding-rate ZIPs). No API key is required.
- **Engine Commit:** `0cc833d` (`main`), .NET SDK `10.0.405`.

## Strategy Logic

### 1. Entry Conditions (Flat Account Only)

All indicators (`EMA(48)`, `ATR(14)`, `RSI(14)`, `ADX(14)`) and the 30-observation rolling funding window (~10 days of 8h settlements) must be initialized, cooldown must be zero, and the drawdown circuit breaker must not be tripped.

- **Regime Gate:** `ADX(14) <= 28` — blocks fading funding extremes during runaway directional breakouts.
- **Short Entry (fade crowded longs, earn positive funding carry):**
  1. Rolling funding z-score `>= +1.5` and latest 8h funding rate `>= +0.00002` (+0.2 bps).
  2. Price stretched above equilibrium: `(Close - EMA(48)) >= 1.0 * ATR(14)`.
  3. Momentum overbought: `RSI(14) >= 60`.
  4. Exhaustion bar confirmation: `Close < Open` or `Close < PreviousClose`.
- **Long Entry (fade crowded shorts, earn negative funding carry):**
  1. Rolling funding z-score `<= -1.5` and latest 8h funding rate `<= -0.00002` (-0.2 bps).
  2. Price stretched below equilibrium: `(EMA(48) - Close) >= 1.0 * ATR(14)`.
  3. Momentum oversold: `RSI(14) <= 40`.
  4. Exhaustion bar confirmation: `Close > Open` or `Close > PreviousClose`.

### 2. Position Sizing & Risk Governance

- **Volatility-Adjusted Sizing:** Risk budget `1.0%` of current account equity (total USDT balance + unrealized PnL) divided by initial stop distance `2.0 * ATR(14)`, capped at `1.0x` account equity notional (`MaxNotionalFraction = 1.0`), and quantized to the instrument's `0.001 BTC` size increment.
- **Protective Stop & Breakeven Trail:** Initial stop at `EntryPrice ± 2.0 * EntryATR`. Once intrabar price moves `1.25 * EntryATR` in favor, the stop moves to breakeven (`EntryPrice`).
- **Exits (first triggered closes the position at market):**
  - Stop-loss hit (intrabar `Low <= Stop` for longs, `High >= Stop` for shorts).
  - Mean-reversion target: close touches/crosses `EMA(48)` or reaches `2.5 * EntryATR` profit.
  - Funding normalization: after at least `4` bars, funding z-score reverts past `±0.25`.
  - Time stop: `72` hourly bars (3 days / 9 funding periods).
- **Post-Loss Cooldown:** Waits `6` bars after any closed losing trade before re-entering.
- **Drawdown Circuit Breaker:** Halts new entries if peak-to-trough equity drawdown reaches `15%`.

## Parameters

| Parameter | Default | Description |
| --- | ---: | --- |
| `fundingWindow` | `30` | Rolling count of 8h funding settlements for mean/stddev/z-score |
| `fundingZEntry` | `1.5` | Minimum `|z|` required to qualify a funding extreme |
| `fundingZExit` | `0.25` | Funding z-score normalization threshold for early exit |
| `minAbsFundingRate` | `0.00002` | Minimum `|rate|` (0.2 bps / 8h) so entries always earn positive carry |
| `equilibriumEmaPeriod` | `48` | Hourly EMA period defining local price equilibrium |
| `atrPeriod` | `14` | Hourly ATR period for stretch, stops, and sizing |
| `rsiPeriod` | `14` | Hourly RSI period for overbought/oversold confirmation |
| `adxPeriod` | `14` | Hourly ADX period for the trend-regime gate |
| `maxAdxForReversion` | `28` | Maximum ADX permitted for mean-reversion entries |
| `stretchAtrMultiple` | `1.0` | Minimum `|Close - EMA| / ATR` stretch to enter |
| `shortRsiThreshold` / `longRsiThreshold` | `60` / `40` | RSI overbought / oversold thresholds |
| `stopAtrMultiple` / `breakevenAtrMultiple` / `profitAtrMultiple` | `2.0` / `1.25` / `2.5` | ATR multiples for stop, breakeven move, and profit target |
| `minHoldBars` / `maxHoldBars` | `4` / `72` | Minimum bars before funding-normalization exit / time stop |
| `riskPerTrade` / `maxNotionalFraction` | `0.01` / `1.0` | Equity risk fraction per trade and max notional leverage cap |
| `cooldownBars` / `maxDrawdownFraction` | `6` / `0.15` | Post-loss cooldown bars and peak-equity drawdown circuit breaker |

## Reproduce the Run

Run all commands from the repository root.

### 1. Build the strategy plugin

```sh
dotnet build examples/community/kifahiwul531-crypto-funding-reversion/Kifahiwul531.FundingRateReversion.csproj -c Release -o ./plugins/funding-reversion
```

### 2. Prepare the 2025 Binance `BTCUSDT-PERP` Parquet catalog

```sh
dotnet run -c Release --project examples/community/kifahiwul531-crypto-funding-reversion/prep/FetchBinancePerpCatalog.csproj -- --output ./catalog --year 2025
```

### 3. Run the backtest via BYTEX CLI

```sh
dotnet run -c Release --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/kifahiwul531-crypto-funding-reversion/backtest.json --output ./reports
```

The engine writes `./reports/kifahiwul531-funding-reversion-btcusdt-2025/result.json`, which matches the submitted `result.json` bit-for-bit across orders, fills, positions, funding settlements, and currency metrics.

### 4. Run the offline xUnit test suite

```sh
dotnet test examples/community/kifahiwul531-crypto-funding-reversion/tests/Kifahiwul531.FundingRateReversion.Tests.csproj -c Release
```

All 7 unit and end-to-end `BacktestEngine` tests run offline on deterministic synthetic streams (decimal `Sqrt`, `RollingFundingWindow`, config validation, short and long funding-spike entries with positive funding accrual, ADX regime gate, and double-run `Reset()` determinism).

## Verified Backtest Results (`result.json`)

- **Run ID:** `kifahiwul531-funding-reversion-btcusdt-2025`
- **Period:** `2025-01-01T00:00:00.015Z` to `2026-01-01T00:00:00Z` (9,855 stream elements: 8,760 1h bars + 1,095 8h funding settlements)
- **Starting Balance:** `100,000.00 USDT` (Margin account, Netting OMS, `ohlcPath` bar execution, 5x default leverage, venue taker/maker fees)
- **Ending Balance:** `100,814.6088163 USDT`
- **Net Realized PnL:** `+814.6088163 USDT` (`+0.8146%`), after `404.433765 USDT` in commissions
- **Funding Settlements Applied (`applied: ["funding"]`):** 2 settlements, net `+6.2573813 USDT` earned (`+0.1905149 USDT` and `+6.0668664 USDT`)
- **Orders / Positions:** `12` orders / `6` closed round-trip positions (`1` long, `5` short; `0` open at end)
- **Win Rate:** `66.67%` (`4` winners, `2` losers; avg winner `+490.55 USDT`, avg loser `-576.93 USDT`, expectancy `+134.73 USDT`)
- **Risk Metrics:** Max Drawdown `1,217.574903 USDT` (`1.21%`), Profit Factor `1.70`, Sharpe `0.41`, Sortino `0.61`, Avg Hold Duration `4h 00m`

### Dataset Source Checksums (SHA-256)

<details>
<summary>Official Binance Vision 2025 monthly ZIP checksums (24 files)</summary>

```text
9ebc05c9b3d5ab3591edf65bc5c7e5dbc2f96c1efc4adc4ea198c651a99a41b1  BTCUSDT-1h-2025-01.zip
077d761098eb5f2dbde65457833b9edab41ea6475284a77fcce0d4bec1bfb5cf  BTCUSDT-1h-2025-02.zip
08043384c3336b0fa3eeee06e113a6f1eceb6d3fbe7b2971e9b9fa83625fdfb9  BTCUSDT-1h-2025-03.zip
2adf7c1be412e43b04a128e997f4cb1e5e7f895f55b6e1bf66621807f221f274  BTCUSDT-1h-2025-04.zip
2e736b9e792d5ae9d4607d7426e4530020762cb898d580b18d3fb0faf9d2ba8e  BTCUSDT-1h-2025-05.zip
d1d9d5dbc540c19dd882305937f864f59ffffe3f5449a6b05b3f95efe7ca4fbc  BTCUSDT-1h-2025-06.zip
3f471677b97cd3c5c21e9c1420bd7d58c1fe4041a3d2e195369277298ca01ea2  BTCUSDT-1h-2025-07.zip
a240d3f766cd5c3db4e0702cf660ae54e327ec67aba169dda55abc90cae055f2  BTCUSDT-1h-2025-08.zip
b15817c45e6ca13a907772591664a57e00b711fecbd4285f2a16ced3c7023019  BTCUSDT-1h-2025-09.zip
b173469216acad36058ecfb0a5432471ec58b3c49032246d4d687dd3af8ae34a  BTCUSDT-1h-2025-10.zip
75c4069b8ff93aa5e4064e885077426fd60f1cf6239a728b2d4ca543c0210d5a  BTCUSDT-1h-2025-11.zip
41e977a06b7806ce1398aca5f9075befffd1e6303db891795f3b179c762709ec  BTCUSDT-1h-2025-12.zip
df725010d55458866eb5a47e9ee708c6796c9d7e77b14c38342cea11f381815e  BTCUSDT-fundingRate-2025-01.zip
e918b90fb33df3a3317feea13807a892047f1ec86eeac100bdb7b3dd83285d46  BTCUSDT-fundingRate-2025-02.zip
a3b95cfb315641fbfddc61eb32adf2a2588afb7a3973a61f464aca007ad43e3f  BTCUSDT-fundingRate-2025-03.zip
01dbb7bd0135f98bd63bdde6b943cde1accc1770cabf92f68a1ec0653ced3888  BTCUSDT-fundingRate-2025-04.zip
e7355e2775b88009c984db1783bb8ed6b5f24ede2b52bb764151b5722d6a5e42  BTCUSDT-fundingRate-2025-05.zip
a1f4a40953740fa83ee9ad97776ff8325d1958654a67f1325614071a983819d4  BTCUSDT-fundingRate-2025-06.zip
b097dff828f6e43fece23db0d3cb98042a9d7bc19693b8cbfd051d88eb973b7b  BTCUSDT-fundingRate-2025-07.zip
1180129860b6e196e8d70bb9719e81573aa6b4acb423ba5ee7f82f10c836f7ab  BTCUSDT-fundingRate-2025-08.zip
21dc6570fc6bffad0e7b5f9e99211b82ad07c95ab4f18c3a2daa3b95ec98344c  BTCUSDT-fundingRate-2025-09.zip
9ecdedab6344fc4cdb154763266b8e09627a71c3cc5574cf868158b541c259c2  BTCUSDT-fundingRate-2025-10.zip
23735400405627d610123e3a43db3e98ae7addb93459cd670e65a7659a5f081b  BTCUSDT-fundingRate-2025-11.zip
35318b789f020b0e04c9043112480743855554e52e1d188437cbdaa67246d51d  BTCUSDT-fundingRate-2025-12.zip
```

</details>
