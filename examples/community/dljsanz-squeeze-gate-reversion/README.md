# Bollinger Squeeze Regime-Gated Mean Reversion (JSON Strategy Document)

A pure declarative version 2.0 strategy document (`strategy.json`, no C# compilation or plugin assembly required) demonstrating volatility-regime gating, band-reclaim confirmation, phase transitions, and multi-node risk management in `Bytex.Documents`.

## Trading Idea

Mean-reversion strategies suffer their worst drawdowns when they fade strong directional breakouts. This document gates lower-band mean-reversion entries behind two explicit range-regime checks and requires a bar-close reclaim instead of catching falling knives:

1. **Volatility compression gate**: `BollingerBands(20, 2.0).width < 0.020` (`2%` relative band width), restricting trades to compressed-range boxes.
2. **Non-trending gate**: `ADX(14) < 22`, blocking entries when directional trend strength expands.
3. **Reclaim trigger**: `cond.cross` (`bars:close` crossing **above** `bb:lower` on `barClose`) paired with `RSI(14) < 45` so entries occur only after price reclaims inside the lower band rather than while still falling outside it.
4. **Account-level risk gates**: `risk.dailyLoss` (`2.0%` of free balance per UTC day) and `risk.cooldown` (`6` bars after any losing trade closes) are wired directly into the entry `cond.all` gate.

## Market, Timeframe & Risk Rules

- **Market**: `BINANCE` Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`), cash account (`100,000 USDT` starting balance, `0.10%` maker / `0.10%` taker fees from venue instrument spec).
- **Timeframe**: 15-minute bars (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`).
- **Position sizing**: `20%` of balance per trade (`act.order` `percentOfBalance`, `onlyWhenFlat: true`).
- **Exit management (`risk.exit`)**:
  - Stop-loss anchored `1.5 * ATR(14)` below the entry fill price.
  - Take-profit target at `1.8R`.
  - Breakeven trailing stop activated at `1.0R`.
  - Time stop closing open positions after `24` bars (6 hours).
- **Phases**: Transitions from `entry` to `manage` on `buy:filled` and returns to `entry` on `protect:closed`.

## Dataset & Exact Reproduction

- **Engine commit**: `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET SDK 10.0.405`)
- **Dataset**: Real Binance Spot `BTCUSDT` 15-minute historical klines from Binance Data Vision (`2026-10-01 00:00:00 UTC` through `2026-11-30 23:45:00 UTC`, `5,856` bars):
  - `BTCUSDT-15m-2026-10.zip` — SHA-256: `c361adf2edd04bd8231226c4bbc0db2b4eed7bd9de7ff17db07f275bc8c49846`
  - `BTCUSDT-15m-2026-11.zip` — SHA-256: `627eae59704122637b3432f382a61f07aa1179a5fe84a10c8934911193523907`

From the repository root:

```sh
# 1. Validate the strategy document (same check run by CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/dljsanz-squeeze-gate-reversion/strategy.json

# 2. Download and verify the public Binance Data Vision monthly kline archives
mkdir -p ./data
curl -sLO --output-dir ./data https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-2026-10.zip
curl -sLO --output-dir ./data https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-2026-11.zip
shasum -a 256 ./data/BTCUSDT-15m-2026-10.zip ./data/BTCUSDT-15m-2026-11.zip
unzip -o ./data/BTCUSDT-15m-2026-10.zip -d ./data
unzip -o ./data/BTCUSDT-15m-2026-11.zip -d ./data

# 3. Populate the local Parquet catalog (instrument + 5,856 15m bars)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT

for csv in ./data/BTCUSDT-15m-2026-10.csv ./data/BTCUSDT-15m-2026-11.csv; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./catalog --file "$csv" --kind bars \
    --instrument bx-market:v2/BINANCE/BTCUSDT \
    --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
    --timestamp-format unix_us --no-header \
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
done

# 4. Run the backtest (no C# plugins needed)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/dljsanz-squeeze-gate-reversion/backtest.json \
  --output ./reports
```

> **Note for geo-restricted regions**: If `catalog fetch-instruments --venue BINANCE` returns HTTP 451 in your region, add `bx-market:v2/BINANCE/BTCUSDT` locally with `bytex catalog add-instrument` (`pricePrecision: 2`, `sizePrecision: 5`, `priceIncrement: "0.01"`, `sizeIncrement: "0.00001"`, `minQuantity: "0.00001"`, `minNotional: "5.00000000 USDT"`, `makerFee: 0.001`, `takerFee: 0.001`). The Binance Data Vision zip archives are served globally from S3.

## Reported Figures (`result.json`)

Verified deterministic across two independent backtest runs (all non-wall-clock fields match identically):

| Metric | Reported Value | Notes / Units |
| --- | --- | --- |
| Document validation | `valid (0 warnings)` | Checked via `bytex documents validate --catalog` |
| Market regime (spot buy-and-hold) | `83,623.59 → 59,612.76 USDT` (`-28.71%`) | 2-month real spot downtrend |
| Bars processed | `5,856` | 15m candles (`2026-10-01` to `2026-11-30` UTC) |
| Total orders / fills / closed positions | `132` / `86` / `43` (`0` open) | Zero denied or rejected orders |
| Starting balance | `100,000.00 USDT` | Cash account |
| Final balance | `97,231.27 USDT` (`97,231.26972205`) | `-2.77%` net return |
| Realized PnL (net of fees) | `-2,768.73 USDT` | Includes `1,700.58 USDT` VIP0 commissions |
| Total commissions | `1,700.58 USDT` | `0.10%` taker/maker fee tier |
| Maximum drawdown | `2,768.73 USDT` (`2.77%`) | Bounded vs `-28.71%` spot drawdown |
| Win rate | `23.3%` (`10` winners / `33` losers) | Average hold duration `01:57:54` |
| Profit factor / Expectancy | `0.18` / `-64.39 USDT` | Honest losing run during a persistent bear market |

### Honest Assessment of the Losing Run

This submission intentionally reports an un-overfitted losing run on a severe `-28.71%` bear-market sample: `1,700.58 USDT` (`61%` of the loss) comes from `0.10%` per-side retail spot fees on 86 market/exit fills, while the remaining `-1,068.15 USDT` reflects long-only mean-reversion drag during sustained downtrend steps. Even in an adverse regime, the `ADX + Bollinger width + daily loss + cooldown` risk stack kept maximum drawdown to `2.77%` instead of `-28.71%`.
