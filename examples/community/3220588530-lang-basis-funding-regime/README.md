# Basis & Funding-Carry Regime Strategy (`BasisFundingRegime`)

An original multi-asset compiled C# strategy plugin for **BYTEX Engine 1.0.1** that trades **Binance USD-margined perpetual futures** (`BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`) on a shared `Margin` account by combining three live market observables:

1. **Cross-market Spot–Perpetual Basis** computed from aligned 1-hour Binance spot and perpetual closes (`basisBps = (perpClose - spotClose) / spotClose * 10_000`), smoothed over 12 hours and standardized over a rolling 168-hour (7-day) window.
2. **Realized 8-hour Perpetual Funding Rates** consumed natively via `SubscribeFundingRates` / `OnFundingRate` and actually settled by `SimulatedExchange` (`applied: ["funding"]`), standardized against a rolling 90-settlement (30-day) history and a fast 3-settlement (24-hour) carry mean.
3. **True 24-hour Aggregated Daily ATR & Multi-Day Trend Structure** (`72h` fast EMA vs `336h` slow EMA, `168h` long breakout channel, `240h` short breakdown channel, `120h` structural exit channel, and Wilder 14-day ATR computed over 24-hour OHLC blocks so hourly candle noise is never mistaken for daily swing volatility).

All pricing, basis, funding, z-score (including fixed-point Newton-Raphson square root), and position-sizing arithmetic runs strictly in `decimal` with `CultureInfo.InvariantCulture`.

---

## Trading Idea & Economic Rationale

Perpetual futures differ fundamentally from spot instruments because leveraged crowding is priced directly into the **spot–perpetual basis** and **8-hour funding settlements**:

- **Crowded-long filter (avoiding euphoric blow-off entries):** Naive trend systems enter long at maximum size right as 8-hour funding spikes above `+3.5 bps` (~`+38%` APR) and perpetual premium stretches beyond `+2.5` standard deviations over spot, paying heavy carry into deleveraging whipsaws. `BasisFundingRegime` blocks new trend longs when either condition is breached and scales long conviction up (`1.20x`) when funding is low/negative (`<= +0.75 bps`) or down (`0.75x`) when funding is elevated (`>= +2.0 bps`).
- **Carry-positive shorting (avoiding negative-funding short squeezes):** Shorting crypto breakdowns blindly during panic flushes exposes shorts to violent squeezes while paying negative funding to longs. Here, trend shorts require both a 10-day (`240h`) structural breakdown and **positive realized funding (`>= +0.5 bps` per 8h)** so stubborn leveraged longs pay carry to the short position every 8 hours.
- **Carry-aligned capitulation rebound (`CapitulationLong`):** When 24-hour funding drops to `<= -0.50 bps` with `fundingZScore <= -1.5` and perpetual trades at a smoothed discount to spot (`<= -1.5 bps`), reclaiming the 3-day (`72h`) EMA opens a reduced-size (`0.75x`) long that collects negative funding while riding forced short covering.
- **Funding-panic exit guard:** Open trend positions exit early if carry flips to extreme adverse levels (`>= +5.0 bps/8h` for longs or `<= -2.0 bps/8h` for shorts) while price stalls across the 3-day EMA.

---

## Markets, Inputs, Entries, Exits, and Risk Rules

### Markets & Timeframe
- **Venue:** `BINANCE` (`AccountType.Margin`, `OmsType.Netting`, `BaseCurrency = USDT`, starting balance `100,000.00 USDT`, default leverage `3x`).
- **Traded perpetual contracts (`CryptoPerpetual`):**
  - `bx-market:v2/BINANCE/BTCUSDT-PERP` (`1h` provider bars + `8h` funding stream)
  - `bx-market:v2/BINANCE/ETHUSDT-PERP` (`1h` provider bars + `8h` funding stream)
  - `bx-market:v2/BINANCE/SOLUSDT-PERP` (`1h` provider bars + `8h` funding stream)
- **Reference spot feeds (`CurrencyPair`, never traded):**
  - `bx-market:v2/BINANCE/BTCUSDT`, `ETHUSDT`, `SOLUSDT` (`1h` provider bars; spot bars older than `65` minutes relative to a perpetual bar invalidate `HasFreshSpot` and block stale-basis entries).
- **Timestamp alignment (zero lookahead):** Every 1-hour bar is stamped at its canonical close millisecond (`openTime + 3_599_999 ms`, i.e. `HH:59:59.999 UTC`), so bar closes always precede the subsequent 8-hour funding settlement (`00:00`, `08:00`, `16:00 UTC`). Incomplete revision bars (`bar.IsRevision`) are ignored.

### Entry Rules (evaluated on closed 1h perpetual bars after warm-up)
1. **`TREND_LONG`:** `EMA(72) > EMA(336)` AND `(EMA(72) - EMA(336)) / DailyATR(14) >= 0.25` AND `Close > DonchianHigh(168, excl)` AND `FastFundingBps <= 3.5` AND `BasisZScore <= 2.5`.
2. **`TREND_SHORT`:** `EMA(72) < EMA(336)` AND `(EMA(72) - EMA(336)) / DailyATR(14) <= -0.25` AND `Close < DonchianLow(240, excl)` AND `FastFundingBps >= 0.5` AND `BasisZScore >= -1.5`.
3. **`CAPITULATION_LONG`:** `FundingZScore <= -1.5` AND `FastFundingBps <= -0.50` AND `SmoothedBasisBps <= -1.5` AND `Close > EMA(72)`.

### Exit Rules
1. **Venue-side protective stop (`StopMarket`, `reduceOnly: true`):** Placed automatically on `OnPositionOpened` at `2.0 * DailyATR(14)` from fill price.
2. **Trailing stop ratchet:** Once favorable excursion reaches `2.0 * DailyATR(14)`, the reduce-only stop ratchets behind the extreme price at `2.2 * DailyATR(14)` whenever it improves by at least `0.25 * DailyATR(14)`.
3. **Structural channel exit (`CHANNEL_EXIT`):** Close below `DonchianLow(120, excl)` for trend longs or above `DonchianHigh(120, excl)` for trend shorts.
4. **Funding-panic exit (`FUNDING_PANIC_EXIT`):** `FastFundingBps >= 5.0` with `Close < EMA(72)` (longs) or `FastFundingBps <= -2.0` with `Close > EMA(72)` (shorts).
5. **Capitulation exits (`TIME_EXIT` / `CARRY_NORMALIZED_EXIT`):** Capitulation longs exit after `168` bars if `Close < EMA(72)`, or if funding turns `> +1.0 bps`, basis turns `> 0 bps`, and `Close < DonchianLow(120, excl)`.
6. **Clean terminal shutdown:** `closePositionsAtEnd: true` closes any open positions at the final simulated timestamp.

### Position Sizing & Multi-Layer Risk Governance
- **Inverse-volatility sizing (`PortfolioRiskGovernor`):** `rawQty = (liveEquity * 0.015 * convictionScale * drawdownScale) / (2.0 * DailyATR(14))`, floored strictly to instrument `SizeIncrement`.
- **Per-asset & portfolio gross exposure caps:** Each asset is capped at `35%` of live equity (`35% * drawdownScale`); total portfolio gross exposure across all three assets is capped at `90%` of live equity (`<= 0.90x` gross leverage).
- **Progressive drawdown throttle:** Drawdown `>= 8%` scales risk budget and exposure caps to `0.65x`; drawdown `>= 16%` scales to `0.40x`.
- **Daily loss circuit breaker:** Both the strategy governor (`4%` UTC daily drawdown pause) and the Engine's native `OrderPolicy.Limits` (`maxLossPerPeriod: "4000 USDT"`, `lossPeriod: "1.00:00:00"`, `onLossLimit: "denyAdds"`, `maxExposure: "95%"`, `maxOpenPositionsPerInstrument: 1`, `maxOpenPositions: 3`) enforce independent outer protection while always allowing reduce-only exits.
- **Post-stop cooldown:** A losing stop-out enforces a `24`-hour re-entry cooldown on that instrument.
- **Realistic execution & margin assumptions:** Binance USD-M maker/taker fees (`0.02%` / `0.05%`), `TieredMarginModel` (`0 -> 5%/2.5%`, `250k -> 10%/5%`, `1M -> 20%/10%`), `probSlippage: 0.15` (`fillModelSeed: 42`), `barVolumeShare: 0.1`, `liquidate: true`, and real 8-hour `funding` settlements.

---

## Dataset Provenance & Research Protocol

- **Engine baseline:** BYTEX Engine `1.0.1`, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`.NET 10.0.405`).
- **Source:** Official Binance public historical archive ([data.binance.vision](https://data.binance.vision)) — no API key or subscription required; all archives are publicly redistributable reference downloads.
- **Coverage:** `2024-01-01` through `2026-11-30` (`35` complete months, `315` monthly `.zip` archives: `3` symbols × `35` months × `{futures/um 1h klines, futures/um fundingRate, spot 1h klines}`).
  - Each asset contains `25,560` perpetual 1h bars, `25,560` spot 1h bars, and `3,195` realized 8h funding rates (`162,945` total rows, `9.3 MB` Parquet catalog, verified clean by `bytex catalog check`).
- **Cryptographic integrity:** The included cross-platform .NET prep tool (`prep/BasisFundingRegime.Prep.csproj`) verifies every downloaded archive against both Binance's official `.zip.CHECKSUM` file and the pinned 315-entry manifest `data.sha256` (manifest SHA-256: `216e7c38212350e4f88be7d2fe6b3fb9d997a417780f855d071cb1030764788f`).
- **Strict In-Sample / Out-of-Sample Split:**
  - **In-Sample design period (`backtest-insample-2024.json`):** `2024-01-01` to `2024-12-31` (`12` months). All architecture choices and round-calendar parameters were frozen on 2024 alone.
  - **Primary Out-of-Sample Holdout (`backtest.json` → `result.json`):** `2025-01-01` to `2026-11-30` (`23` untouched months, hermetically sealed from 2024 with its own warm-up period).

---

## Verified Results & Diagnostics

### Primary Submission (`backtest.json` → `result.json`, Out-of-Sample `2025-01-01` to `2026-11-30`)

Every figure below is taken directly from the unedited Engine export `result.json` (all monetary figures in `USDT`):

| Metric | Value in `result.json` |
| --- | ---: |
| Run ID | `basis-funding-regime-oos-2025-2026` |
| Starting balance | `100,000.00 USDT` |
| Ending balance | **`117,978.24269196 USDT`** |
| Net P&L / Return | **`+17,978.24269196 USDT` (`+17.98%`)** |
| Realized trading P&L (sum of positions, net of fees, excl. funding) | `+18,820.92177919 USDT` |
| Total commissions paid | `1,444.18936081 USDT` |
| Net funding P&L (`2,506` real 8h settlements) | `-842.67908723 USDT` (`+723.29` received across `1,047` / `-1,565.97` paid across `1,459`) |
| Exact P&L reconciliation (`positions + funding`) | `18,820.92177919 - 842.67908723 = 17,978.24269196 USDT` |
| Max drawdown | `16,492.15779383 USDT` (`13.47%`) |
| Sharpe ratio / Sortino ratio | `0.61` / `1.06` |
| Profit factor / Expectancy | `1.46` / `+204.58 USDT` |
| Orders / Fills / Positions | `242` orders (`150` market filled, `34` stop filled, `58` stop canceled) / `184` fills / `92` closed (`0` open) |
| Win rate (Winners / Losers) | `43.5%` (`40` / `52`, `0` breakeven) |
| Average winner / Average loser | `+1,482.54 USDT` / `-778.47 USDT` (`1.90:1` payoff ratio) |
| Largest winner / Largest loser | `+5,852.45 USDT` / `-2,141.59 USDT` |
| Average holding duration | `9d 02h 13m` |
| Applied capabilities / Margin source | `funding` / `venueWideDefault` |
| Denied orders / Liquidations / Faulted strategies | `0` / `0` / `0` |

#### Per-Asset & Direction Breakdown (Primary OOS `2025-01-01` to `2026-11-30`)

| Slice | Closed Positions | Win Rate | Position Realized P&L (USDT) | Net Funding (USDT) |
| --- | ---: | ---: | ---: | ---: |
| `BTCUSDT-PERP` | `28` | `50.0%` (`14/28`) | `+11,401.07` | `-311.23` (`885` rows) |
| `ETHUSDT-PERP` | `29` | `37.9%` (`11/29`) | `+4,927.64` | `-390.93` (`790` rows) |
| `SOLUSDT-PERP` | `35` | `42.9%` (`15/35`) | `+2,492.20` | `-140.51` (`831` rows) |
| **Long positions** | `66` | `39.4%` (`26/66`) | `+7,409.24` | — |
| **Short positions** | `26` | `53.8%` (`14/26`) | `+11,411.68` | — |

### In-Sample vs Out-of-Sample, Ablations, and R8.25 Bar-Order Uncertainty Audit

| Configuration | Window | Positions | Ending Equity (USDT) | Return | Max DD | Sharpe / Sortino | Profit Factor | Net Funding (USDT) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `backtest-insample-2024.json` (IS, Gates ON) | `2024-01`..`2024-12` | `54` | `109,919.54` | `+9.92%` | `11.89%` | `0.65 / 1.09` | `1.44` | `-1,561.45` |
| IS Ablation (`enableFundingBasisGates: false`) | `2024-01`..`2024-12` | `68` | `97,539.43` | `-2.46%` | `17.17%` | `-0.13 / -0.18` | `0.99` | `-2,082.71` |
| **`backtest.json` (Primary OOS, `ohlcPath`)** | `2025-01`..`2026-11` | `92` | **`117,978.24`** | **`+17.98%`** | **`13.47%`** | **`0.61 / 1.06`** | **`1.46`** | **`-842.68`** |
| `backtest-highfirst.json` (OOS, R8.25 `highFirst`) | `2025-01`..`2026-11` | `92` | `117,978.24` | `+17.98%` | `13.47%` | `0.61 / 1.06` | `1.46` | `-842.68` |
| `backtest-lowfirst.json` (OOS, R8.25 `lowFirst`) | `2025-01`..`2026-11` | `92` | `117,978.24` | `+17.98%` | `13.47%` | `0.61 / 1.06` | `1.46` | `-842.68` |
| `backtest-nogates-oos.json` (OOS, Gates OFF) | `2025-01`..`2026-11` | `109` | `126,465.08` | `+26.47%` | `11.99%` | `0.70 / 1.23` | `1.52` | `-760.08` |
| `backtest-full-2024-2026.json` (Continuous 35m) | `2024-01`..`2026-11` | `152` | `117,191.29` | `+17.19%` | `13.78%` | `0.41 / 0.68` | `1.28` | `-2,335.86` |

### Key Analytical Findings (Disclosed Without Post-Hoc Re-Tuning)
1. **Cross-regime generalization:** Frozen 2024 parameters carried almost unchanged risk-adjusted stability into the untouched 23-month 2025–2026 holdout (`PF 1.44 -> 1.46`, `Sharpe 0.65 -> 0.61`, `Sortino 1.09 -> 1.06`, `Expectancy +212.61 -> +204.58 USDT`), with all three assets and both long and short books profitable out of sample.
2. **Honest ablation disclosure (`Gates ON` vs `Gates OFF`):**
   - In **high-carry 2024**, the funding + basis gates added **`+12.38 pp`** (`+9.92%` vs `-2.46%`), cut drawdown by `5.28 pp` (`11.89%` vs `17.17%`), and saved `521.26 USDT` in funding bleed.
   - In **2025–2026 OOS**, the carry-positive short gate again proved strongly additive — cutting shorts from `56` down to `26` while lifting short win rate from `41.1%` to **`53.8%`** (`+11,411.68` vs `+9,861.63 USDT`), doubling `BTCUSDT-PERP` P&L (`+11,401.07` vs `+5,467.88 USDT`), and cutting total commissions by `26.6%` (`1,444.19` vs `1,967.68 USDT`). However, the secondary `CapitulationLong` sleeve opened `13` additional counter-trend longs during extended 2025–2026 selloffs, pulling gated long P&L below the un-gated trend baseline (`+7,409.24` vs `+17,363.53 USDT`) so `Gates OFF` posted higher headline OOS return (`+26.47%` vs `+17.98%`). Per strict holdout discipline, we intentionally leave `CapitulationLong` untouched rather than retroactively deleting it after seeing OOS results.
3. **Zero R8.25 bar-order uncertainty:** Because stops sit at `2.0 * DailyATR(14)` (~`8–12%`) and structural exits evaluate on closed bars, `OhlcPath`, `HighFirst`, and `LowFirst` produce **identical** trades, fills, and ending equity (`117,978.24269196 USDT`, `0.00 USDT` uncertainty spread).
4. **Bit-exact determinism:** Running `backtest.json` twice back-to-back into separate report directories produced byte-identical `equityCurves`, `fills`, `positions`, `funding`, and `endingBalance`.

---

## How to Reproduce

Run all commands from the **repository root** with the `.NET 10` SDK (`10.0.100+`, verified on `10.0.405`):

### 1. Build the strategy plugin and run the unit + end-to-end test suite
```sh
dotnet build examples/community/3220588530-lang-basis-funding-regime/BasisFundingRegime.csproj \
  --configuration Release -o ./plugins/basis-funding-regime

dotnet test examples/community/3220588530-lang-basis-funding-regime/tests/BasisFundingRegime.Tests.csproj \
  --configuration Release
```
The test suite runs `18` xUnit tests covering fixed-point decimal math (`DecimalMath.Sqrt`), `RollingDecimalStats`, hostile comma-decimal culture formatting, spot-freshness & 24h daily ATR aggregation, `PortfolioRiskGovernor` sizing/throttling/cooldowns, funding & basis gating, and `BacktestEngine` `Reset()` determinism.

### 2. Download, SHA-256 verify, and build the Binance Parquet catalog
```sh
dotnet run --project examples/community/3220588530-lang-basis-funding-regime/prep/BasisFundingRegime.Prep.csproj \
  --configuration Release -- \
  --catalog ./catalog-basis-funding \
  --raw ./catalog-basis-funding-raw \
  --start 2024-01 \
  --end 2026-11 \
  --verify-manifest examples/community/3220588530-lang-basis-funding-regime/data.sha256

dotnet run --project src/Bytex.Cli --configuration Release -- catalog check --path ./catalog-basis-funding
```

### 3. Run the primary Out-of-Sample backtest (reproduces `result.json`)
```sh
dotnet run --project src/Bytex.Cli --configuration Release -- \
  --plugins ./plugins \
  backtest \
  --config examples/community/3220588530-lang-basis-funding-regime/backtest.json \
  --output ./reports
```
The Engine writes `./reports/basis-funding-regime-oos-2025-2026/result.json`, `summary.txt`, `funding.csv`, and `tearsheet.html`.

### 4. Optional: run the In-Sample, Ablation, R8.25 Bar-Order, and Full 35-Month configurations
```sh
for cfg in backtest-insample-2024.json backtest-nogates-oos.json backtest-highfirst.json backtest-lowfirst.json backtest-full-2024-2026.json; do
  dotnet run --project src/Bytex.Cli --configuration Release -- \
    --plugins ./plugins \
    backtest \
    --config "examples/community/3220588530-lang-basis-funding-regime/$cfg" \
    --output ./reports
done
```
