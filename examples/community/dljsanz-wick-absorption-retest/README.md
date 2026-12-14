# Volume-Confirmed Wick Absorption & Delayed Retest (C# Plugin)

An original compiled C# community strategy (`Dljsanz.WickAbsorption.WickAbsorptionRetestStrategy`) built for `BYTEX` using fixed-point `decimal` arithmetic, delayed maker limit entries inside absorption wicks, and multi-layered risk controls.

## Trading Idea

Short-timeframe crypto spot strategies that chase candle closes with market orders are heavily eroded by round-trip exchange fees (`20 bps` on Binance Spot VIP0) and low-volume false bounces.

This strategy splits absorption detection from execution into two steps:

1. **Absorption signal bar (15m close)**:
   - Bullish reclaim candle (`close >= open`) with a deep lower wick (`lowerWick / range >= 0.50`) and meaningful volatility (`range >= 0.65 * ATR(14)`).
   - **Absolute volume gate**: bar volume must be at least `1.35x` the out-of-sample rolling `SMA(volume, 20)` so low-volume dead-cat bounces are skipped.
   - **Structural support & anti-chasing filter**: the wick low sweeps into or below `EMA(25)` or `BollingerLower(20, 2.0)`, while `RSI(14) <= 65`.
2. **Delayed limit retest entry (no close chasing)**:
   - Instead of buying the bar close at market, the strategy posts a resting `GTC` **Limit Buy** at `low + 0.45 * lowerWick` (inside the 38.2%–50% wick retest zone) for up to `2` subsequent bars. If price runs away without retesting or breaks the planned stop level first, the unfilled order is canceled.
   - **Fee-coverage gate**: skips setups whose expected `2.2R` reward is below `2.5x` the instrument's round-trip fee (`makerFee + takerFee`).

## Market, Timeframe & Risk Rules

- **Market**: `BINANCE` Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`), cash account (`100,000 USDT` starting balance, `0.10%` maker / `0.10%` taker fees from venue instrument spec).
- **Timeframe**: 15-minute bars (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`).
- **Position sizing**: Risk-budget sizing (`1.0%` of free USDT balance divided by entry-to-stop distance), capped at `35%` of free USDT notional and quantized via `Instrument.MakeQuantity`.
- **Exit & risk management**:
  - Protective `reduceOnly` `StopMarket` anchored at `absorptionLow - 0.35 * ATR(14)`. Includes an `OnOrderRejected` failsafe that immediately flattens the position if an intrabar gap already moved through the stop trigger on the fill bar.
  - Protective `reduceOnly` `Limit` take-profit at `2.2R`, with local OCO sibling cancellation on fill.
  - **Breakeven ratchet**: once a bar closes `>= 1.0R` in profit, modifies the stop trigger up to `entry + roundTripFeeBuffer`.
  - **Time stop**: closes stagnant positions after `32` bars (8 hours).
  - **Account circuit breakers**: halts new entries for the UTC day after `2.5%` realized daily loss and enforces a `4`-bar cooldown after any losing position closes.

## Dataset & Exact Reproduction

- **Engine commit**: `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET SDK 10.0.405`)
- **Dataset**: Real Binance Spot `BTCUSDT` 15-minute historical klines from Binance Data Vision (`2026-10-01 00:00:00 UTC` through `2026-11-30 23:45:00 UTC`, `5,856` bars):
  - `BTCUSDT-15m-2026-10.zip` — SHA-256: `c361adf2edd04bd8231226c4bbc0db2b4eed7bd9de7ff17db07f275bc8c49846`
  - `BTCUSDT-15m-2026-11.zip` — SHA-256: `627eae59704122637b3432f382a61f07aa1179a5fe84a10c8934911193523907`

From the repository root:

```sh
# 1. Download and verify the public Binance Data Vision monthly kline archives
mkdir -p ./data
curl -sLO --output-dir ./data https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-2026-10.zip
curl -sLO --output-dir ./data https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-2026-11.zip
shasum -a 256 ./data/BTCUSDT-15m-2026-10.zip ./data/BTCUSDT-15m-2026-11.zip
unzip -o ./data/BTCUSDT-15m-2026-10.zip -d ./data
unzip -o ./data/BTCUSDT-15m-2026-11.zip -d ./data

# 2. Populate the local Parquet catalog (instrument + 5,856 15m bars)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

for csv in ./data/BTCUSDT-15m-2026-10.csv ./data/BTCUSDT-15m-2026-11.csv; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./catalog --file "$csv" --kind bars \
    --instrument bx-market:v2/BINANCE/BTCUSDT \
    --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
    --timestamp-format unix_us --no-header \
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
done

# 3. Build the strategy plugin and stage it into ./plugins/
dotnet build examples/community/dljsanz-wick-absorption-retest/Dljsanz.WickAbsorption.csproj -c Release
mkdir -p ./plugins/wick-absorption
cp examples/community/dljsanz-wick-absorption-retest/bin/Release/net10.0/Dljsanz.WickAbsorption.dll ./plugins/wick-absorption/

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/dljsanz-wick-absorption-retest/backtest.json \
  --output ./reports
```

> **Note for geo-restricted regions**: If `catalog fetch-instruments --venue BINANCE` returns HTTP 451 in your region, create `btcusdt.json` with `CurrencyPair` (`id: "bx-market:v2/BINANCE/BTCUSDT"`, `pricePrecision: 2`, `sizePrecision: 5`, `priceIncrement: "0.01"`, `sizeIncrement: "0.00001"`, `minQuantity: "0.00001"`, `minNotional: "5.00000000 USDT"`, `makerFee: 0.001`, `takerFee: 0.001`) and import it via `bytex catalog add-instrument --path ./catalog --file btcusdt.json`. The Binance Data Vision archives are served from S3 without regional blocks.

## Reported Figures (`result.json`)

Verified deterministic across two independent backtest runs (all non-wall-clock fields match identically):

| Metric | Reported Value | Notes / Units |
| --- | --- | --- |
| Market regime (spot buy-and-hold) | `83,623.59 → 59,612.76 USDT` (`-28.71%`) | Severe 2-month real spot downtrend |
| Bars processed | `5,856` | 15m candles (`2026-10-01` to `2026-11-30` UTC) |
| Total orders / fills / closed positions | `57` / `24` / `12` (`0` open) | High selectivity via volume + wick + retest gates |
| Starting balance | `100,000.00 USDT` | Cash account |
| Final balance | `99,917.00 USDT` (`99,916.99661973`) | `-0.08%` net return |
| Realized PnL (net of fees) | `-83.00 USDT` | Gross PnL before fees: `+758.87 USDT` |
| Total commissions | `841.87 USDT` | `0.10%` maker & taker fees on every fill |
| Maximum drawdown | `549.55 USDT` (`0.55%`) | Strictly contained vs `-28.71%` spot drawdown |
| Win rate | `33.3%` (`4` winners / `8` losers) | Positive skew (`2.2R` targets + `1.0R` breakeven) |
| Sharpe / Sortino ratio | `0.45` / `0.68` | Reported by Engine |
| Profit factor / Expectancy | `0.89` / `-6.92 USDT` | Honest net-of-fee figure on VIP0 spot fee tier |

### Honest Fee-Tier Assessment

This run is deliberately reported **with full `0.10%` VIP0 spot fees** and **without curve-fitting to the test window**. Across a `-28.71%` BTC drawdown, the strategy generated `+758.87 USDT` gross PnL while keeping peak-to-trough drawdown to `0.55%`, leaving `-83.00 USDT` net after `841.87 USDT` in retail spot commissions — directly illustrating why fee structure (`20 bps` round-trip spot vs lower maker tiers) dominates short-horizon crypto execution.
