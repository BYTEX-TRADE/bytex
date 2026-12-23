# Efficiency-Ratio Dual-Regime Scale-Out (`zoe-leaf-efficiency-regime-scaleout`)

A compiled C# plugin strategy for BYTEX that uses **Kaufman's Efficiency Ratio (ER)** to partition market conditions into three mutually exclusive regimes — **trending**, **range-bound**, and a **neutral dead zone** — pairing regime-specific entries with **fee-aware risk sizing**, **two-stage partial take-profit scale-outs**, **breakeven stop ratcheting**, **ATR chandelier trailing**, and **restart-safe state persistence** (`OnSave` / `OnLoad`).

All price, quantity, indicator, and risk calculations use exact fixed-point `decimal` arithmetic and `CultureInfo.InvariantCulture`.

---

## Trading Idea & Mechanics

### 1. Regime Classifier (Kaufman Efficiency Ratio)

Over a rolling window of $N = 48$ closed bars (`EfficiencyPeriod`), the strategy computes the ratio of net directional displacement to total path length:

$$\text{ER}_t = \frac{|C_t - C_{t-N}|}{\sum_{i=t-N+1}^{t} |C_i - C_{i-1}|} \in [0, 1]$$

- **Trending Regime** (`ER >= 0.36`): price is moving directionally with low path noise.
- **Range-Bound Regime** (`ER <= 0.16`): price is oscillating without net progress.
- **Neutral Dead Zone** (`0.16 < ER < 0.36`): no new entries are taken, deliberately skipping ambiguous whipsaw tape.

A volatility floor (`ATR(48) / Close >= 0.0005`) and a **fee-aware edge filter** (`plannedPartialTarget / Close >= 2.2 * (TakerFee + MakerFee)`) prevent entering trades whose expected excursion cannot clear execution costs.

### 2. Entry Conditions (Long-Only Spot)

- **Trend Continuation (`ENTRY_TREND`)**:
  - `ER >= 0.36`
  - `HMA(48) > HMA(144)` and `HMA(48)` is strictly rising over the prior bar
  - `Close > HMA(48)`
  - `52 <= RSI(24) <= 76` (positive momentum without extreme exhaustion)
  - Initial risk distance: `4.2 * ATR(48)`
- **Range Mean-Reversion (`ENTRY_RANGE`)**:
  - `ER <= 0.16`
  - `Close <= BollingerLower(72, 2.0)` and `RSI(24) <= 38`
  - Upside room to `BollingerMiddle(72, 2.0)` is at least `2.0 * ATR(48)`
  - Initial risk distance: `3.5 * ATR(48)`

### 3. Position Sizing & Risk Rules

- **Risk-Budget Sizing**: risks `1.0%` of free quote balance (`USDT`) over the initial stop distance, capped by both `25%` of free quote balance and `0.50 BTC` max order size, floored to `Instrument.SizeIncrement`.
- **Two-Stage Scale-Out & Stop Management**:
  1. Immediately upon full entry fill, submits a `reduceOnly` protective **`StopMarket`** for 100% of open size and a `reduceOnly` **`Limit`** take-profit for **50%** of open size (`1.0R` in Trend mode; `60%` of the distance to `BollingerMiddle` in Mean-Reversion mode).
  2. When the 50% limit scale-out fills, automatically calls `ModifyOrder` to shrink the protective stop quantity to the remaining runner and **ratchet the stop trigger to breakeven + `0.25%` fee buffer**.
  3. **Trend Runner Exit**: trails upward with an ATR chandelier (`highestClose - 3.5 * ATR(48)`). Before partial scale-out, a structural trend break (`barsHeld >= 36`, `HMA(48) < HMA(144)`, `Close < HMA(144) - 0.5 * ATR(48)`) exits early.
  4. **Range Runner Exit**: closes when `Close >= BollingerMiddle(72, 2.0)` or at the `120`-bar time stop.
- **Post-Trade Cooldown**: waits `10` bars after any exit (`baseCooldownBars = 10`; class default `2`) and `30` bars after a realized loss (`lossCooldownBars = 30`) before re-entering.
- **Restart Persistence**: persists active regime, order IDs, entry price, risk unit, stop price, runner high-water mark, partial-exit flag, hold count, and cooldown via `OnSave()` / `OnLoad(...)`.

---

## Market, Dataset & Backtest Configuration

- **Engine Commit**: `a0e400c` (`BYTEX 0.11.0`, `.NET 10`)
- **Market / Timeframe**: `bx-market:v2/SIM/BTCUSDT` (Spot, `1`-minute bars: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset**: Deterministic synthetic random-walk catalog generated directly by `examples/Bytex.Examples` (`TestData.RandomWalkBars`, default `seed = 7`, `startPrice = 50000`, `10000` bars covering `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z`). No external downloads or subscriptions required.
- **Venue & Cost Model**: `SIM` (`Cash`, `Netting`), starting balances `100,000 USDT` + `1 BTC`, instrument maker/taker fees `0.10%` / `0.10%` (`MakerTakerFeeModel`), `barExecution = ohlcPath`, `probFillOnLimit = 1.0`, `probSlippage = 0.0`, `fillModelSeed = 42`, `rejectStopOrdersAtMarket = true`, default `FillSizing = AvailableSize` (`BarVolumeShare = 0.10`).

---

## Exact Commands to Build & Reproduce

Run all commands from the repository root:

```bash
# 1. Build the C# strategy plugin assembly into a plugin directory
dotnet build examples/community/zoe-leaf-efficiency-regime-scaleout/ZoeLeafEfficiencyRegime.csproj \
  -c Release \
  -o ./plugins/zoe-leaf-efficiency-regime-scaleout

# 2. Generate the deterministic 10,000-bar sample catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 3. Run the backtest via the BYTEX CLI
dotnet run --project src/Bytex.Cli -- \
  --plugins ./plugins \
  backtest \
  --config examples/community/zoe-leaf-efficiency-regime-scaleout/backtest.json \
  --output ./reports
```

The Engine writes `reports/zoe-leaf-efficiency-regime-scaleout/result.json` (committed verbatim as `result.json` in this directory).

---

## Reproducible Verification Figures

All monetary figures are settled in **USDT** (`BTC` starting and ending balances remain `1.00 BTC`):

| Metric | Value | Currency / Unit |
| --- | ---: | --- |
| Bars processed (`iterations`) | `10,000` | 1-minute bars |
| Faulted strategies | `0` | count |
| Total orders | `87` | orders (`61` filled, `26` canceled, `0` rejected) |
| Total fills | `75` | fills |
| Closed / open positions | `25` / `0` | positions (`23` Trend, `2` Mean-Reversion) |
| Win rate (winners / losers) | `64.0%` (`16` / `9`) | percent / count |
| Starting balance | `100,000.00` | USDT |
| Final account value (`endingBalance`) | `100,286.75196928` | USDT |
| Net realized PnL | `+286.75196928` (`+0.29%`) | USDT |
| Total commissions paid | `1,250.82189451` | USDT |
| Maximum drawdown | `426.65727088` (`0.42%`) | USDT |
| Sharpe / Sortino ratio | `2.43` / `4.57` | annualized |
| Profit factor / Expectancy | `1.29` / `+11.47` | ratio / USDT per trade |

### Intra-Bar Order Sensitivity Check (`HighFirst` vs `LowFirst`)

Per `docs/concepts/backtesting.md`, the configuration was also re-run with `barExecution` set to `highFirst` and `lowFirst`. All three modes (`ohlcPath`, `highFirst`, `lowFirst`) produced identical trading outcomes (`87` orders, `25` closed positions, `64.0%` win rate, `100,286.75` USDT ending balance, `426.66` USDT max drawdown), confirming that stops and targets are wide enough not to depend on assumed intra-bar path ordering.
