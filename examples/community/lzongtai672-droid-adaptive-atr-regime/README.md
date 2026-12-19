# Adaptive ATR Momentum Pullback

An original v2.0 Bytex strategy document that combines **structural dual-EMA trend momentum**, an **ATR Z-score volatility regime filter**, and an **intraday RSI value-zone pullback reclaim trigger**, paired with **exposure-capped ATR risk sizing** and an **adaptive ATR chandelier trailing exit**.

---

## Trading Idea & Market Microstructure Motivation

On 1-minute crypto spot bars with realistic `0.10%` maker / `0.10%` taker fees (`0.20%` round-trip commission hurdle) and volume-bounded execution (`10%` of bar volume per fill):

1. **Unfiltered trend crossovers** (such as a raw `10/30` EMA cross) churn through low-volatility consolidation where expected bar displacement is smaller than the `20 bps` round-trip fee, resulting in negative net expectancy despite positive gross price capture.
2. **Counter-trend range bounces** without a structural trend filter buy into macro breakdowns, while static non-trailing targets can leave capital trapped if price drifts without touching a fixed midpoint.
3. **Uncapped `riskPercent` sizing** stakes nearly the entire cash balance whenever an anchor stop sits close to entry, inflating commissions and drawdown.

**Adaptive ATR Momentum Pullback** addresses all three failure modes inside the built-in Bytex document node catalog (`schemaVersion: "2.0"`, zero custom plugins required):

- **Trade with structural drift, enter on value pullbacks:** Only look for long setups when medium-term momentum sits above a rising macro baseline, then wait for a shallow intraday pullback that cools RSI into a neutral value zone before reclaiming a fast trigger EMA on a confirmed bar close.
- **Refuse compressed chop:** Require rolling ATR volatility Z-score to sit above a minimum regime floor so trades are only taken when bar range expansion justifies exchange transaction fees.
- **Bound tail risk and exposure simultaneously:** Size every entry from exact ATR stop distance (`riskPercent`) while enforcing an explicit `maxPercentOfBalance` ceiling (`25%`), and manage open risk via a dynamic ATR chandelier trailing stop, R-multiple profit target, time stop, post-loss cooldown, and UTC daily loss circuit breaker.

---

## Specification

| Item | Configuration |
| --- | --- |
| **Market & Instrument** | `bx-market:v2/SIM/BTCUSDT` (Spot `BTC/USDT`, price tick `0.01 USDT`, size step `0.000001 BTC`, maker/taker fee `0.10%` / `0.10%`) |
| **Input Data & Timeframe** | `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (`1-minute` last-price bars, evaluated on `barClose`) |
| **Macro Trend Filter (`regimeOk`)** | `EMA(40) > EMA(140)` **and** 20-bar `Slope(EMA(140)) > 0` |
| **Volatility Filter (`regimeOk`)** | 60-bar `ZScore(ATR(14)) > -0.3` (blocks compressed dead-zone chop) |
| **Pullback Entry (`pullbackOk`)** | `40 < RSI(14) < 62` **and** bar `Close` crosses **above** `EMA(12)` on `barClose` |
| **Risk Governance Gates (`entryGate`)** | `risk.cooldown` (`20` bars after any losing trade) **and** `risk.dailyLoss` (`2.0%` of free quote balance per UTC day) |
| **Position Sizing (`buy`)** | `act.order` market buy (`onlyWhenFlat: true`), `riskPercent = 0.75%` against `Close - 2.5 × ATR(14)`, capped at `maxPercentOfBalance = 25%` |
| **Adaptive Exit Rules (`protect`)** | `risk.exit`: initial protective stop at `Entry - 2.5 × ATR(14)`; profit target at `4.0 R`; once unrealized gain reaches `1.2 R`, switches to an **ATR chandelier trailing stop** at `Close - 2.2 × ATR(14)`; `timeStopBars = 360` (`6 hours`) |
| **Phase Machine** | `entry` (initial) → `manage` on `buy:filled`; `manage` → `entry` on `protect:closed` |

---

## Exact Reproduction Commands

Verified on Bytex commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`0.11.0`, `.NET SDK 10.0.405`).

Run all commands below from the **repository root** (`bytex/`). Replace `lzongtai672-droid-adaptive-atr-regime` with this directory's name if renamed for your GitHub handle.

### 1. Generate the deterministic 5,000-bar input catalog
`examples/Bytex.Examples` ships `TestData.RandomWalkBars` (`seed = 7`, `startPrice = 50000`, `count = 5000`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, `SIM/BTCUSDT` spot with `0.001` maker/taker fees):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

### 2. Validate `strategy.json` (structural, semantic, catalog context, and live rules)
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lzongtai672-droid-adaptive-atr-regime/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lzongtai672-droid-adaptive-atr-regime/strategy.json --catalog ./catalog --environment backtest
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lzongtai672-droid-adaptive-atr-regime/strategy.json --catalog ./catalog --environment live
```
Expected validator output: `Adaptive ATR Momentum Pullback: valid (0 warnings)`.

### 3. Run the backtest configuration
`backtest.json` configures a `SIM` cash account starting with `1,000,000 USDT` and `10 BTC`, `ohlcPath` bar execution, `makerTaker` instrument fees (`0.10%`), `availableSize` volume-bounded matching (`barVolumeShare = 0.10`), and `fillModelSeed = 42`:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/lzongtai672-droid-adaptive-atr-regime/backtest.json --output ./reports
```

The engine writes `./reports/adaptive-atr-regime-5k/result.json`, matching the submitted `result.json`.

---

## Key Figures for Reviewer Verification (`result.json`)

All monetary amounts are denominated in **`USDT`**; base asset quantities are in **`BTC`**.

| Metric | Verified Value (`result.json`) | Unit / Notes |
| --- | ---: | --- |
| **Period** | `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` | `5,000` 1-minute bars |
| **Starting Balances** | `1,000,000.00 USDT` + `10.000000 BTC` | Cash account (`SIM-001`) |
| **Total Orders / Total Fills** | `91` orders / `206` fills | `180` fills volume-bounded at `10%` bar share (`108.880865 BTC`) |
| **Positions** | `13` total (`12` closed, `1` open) | `9` winners, `3` losers (`05:26:45` avg hold) |
| **Win Rate** | `75.0%` (`0.75`) | Over closed positions |
| **Final Account Equity (`USDT`)** | `1,013,890.95012382` | `USDT` (`equityCurves.USDT[-1].equity`) |
| **Ending Wallet Balances** | `776,725.19967354 USDT` + `14.122893 BTC` | Reflects `+4.122893 BTC` open long at run end |
| **Total Net PnL** | `+13,890.95012382` (`+1.39%`) | `USDT` (`+12,655.77` realized, `+1,235.18` unrealized) |
| **Total Commissions Paid** | `6,317.28679163` | `USDT` (`0.10%` maker/taker rate) |
| **Maximum Drawdown** | `4,915.70950272` (`0.49%`) | `USDT` (`2.83x` net PnL / max DD over 3.47 days) |
| **Sharpe / Sortino Ratio** | `8.03` / `26.18` | Annualized from daily equity curve |
| **Profit Factor / Expectancy** | `2.97` / `+1,068.07 USDT` | Per closed position |
