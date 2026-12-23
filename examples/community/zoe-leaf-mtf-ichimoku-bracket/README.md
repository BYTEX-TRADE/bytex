# Multi-Timeframe Ichimoku Cloud + Stochastics Bracket (`zoe-leaf-mtf-ichimoku-bracket`)

A compiled C# plugin strategy for BYTEX that combines **deterministic higher-timeframe (HTF) bar aggregation**, a **15-minute `Ichimoku` Cloud regime filter** (Tenkan-sen, Kijun-sen, Kumo cloud, and Chikou Span confirmation), **1-minute `Stochastics` oversold pullback entries**, and **atomic native `OrderFactory.BracketOrder` execution** (OTO market entry linked to OUO `StopMarket` stop-loss and `Limit` take-profit).

All price, quantity, OHLCV aggregation, indicator, and risk calculations use exact fixed-point `decimal` arithmetic and `CultureInfo.InvariantCulture`.

---

## Trading Idea & Mechanics

### 1. Deterministic Higher-Timeframe Aggregation (Zero Lookahead)

The strategy subscribes to `1`-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`) and deterministically rolls them into UTC-aligned `15`-minute OHLCV buckets (`CandleOrigin.Computed`). Only **closed** 15-minute candles ever update the HTF `Ichimoku(9, 26, 52, 26)` and `AverageTrueRange(14)` indicators, eliminating lookahead bias.

### 2. Higher-Timeframe Regime Filter (15-Minute `Ichimoku`)

A new long setup is permitted only when the latest closed 15-minute bar satisfies all four Ichimoku trend conditions:

- `LastHtfClose > CloudTop` (price above the displaced Kumo cloud over the current bar)
- `CloudIsBullish == true` (Senkou Span A >= Senkou Span B)
- `ConversionLine >= BaseLine` (Tenkan-sen >= Kijun-sen)
- `LastHtfClose > ChikouReference` (Chikou Span above historical close `26` HTF bars ago)
- Current 1-minute `Close > CloudTop`

### 3. Lower-Timeframe Entry Trigger (1-Minute `Stochastics(14, 3)`)

Inside the bullish 15-minute regime, the strategy waits for a short-term mean-reverting pullback and upward turn:

- Prior bar `%K <= 35` and `%K <= %D`
- Current bar `%K > %D` and `%K > prior %K`
- Bullish reversal bar (`Close > Open`)

### 4. Risk Sizing, Native Bracket Orders & Exits

- **Kijun-Anchored Stop Bounded by HTF ATR**: computes distance to the 15-minute Kijun-sen (`BaseLine`) plus `0.25 × HTF ATR(14)`, clamped to `[0.9 × HTF ATR, 1.6 × HTF ATR]`.
- **Take-Profit & Fee-Edge Filter**: sets the limit target at `2.2R` (`rewardToRisk = 2.2`) and skips any setup whose expected target distance is smaller than `3.0 × (TakerFee + MakerFee)`.
- **Risk-Budget Sizing**: risks `0.5%` of free quote balance (`USDT`) to the stop distance, capped by `25%` of free quote balance and `0.095 BTC` maximum order size so entries and protective stops clear single-bar `BarVolumeShare = 0.10` participation cleanly.
- **Atomic Native Bracket (`SubmitOrderList`)**: submits `OrderFactory.BracketOrder(...)` with an OTO `Market` entry linked to OUO `StopMarket` stop-loss and `Limit` take-profit (`manageContingentOrders = false` because `SIM` enforces native OUO contingencies).
- **Macro Cloud Invalidation**: if a closed 15-minute bar breaks below `CloudBottom` while a position is open, cancels working bracket exits and flattens immediately (`HTF_CLOUD_BREAK`).
- **Post-Trade Cooldown & Persistence**: waits `15` bars after a closed winner and `45` bars after a realized loss. Implements `OnSave()` / `OnLoad(...)` (persisting the partial HTF bucket, prior Stochastics state, active order IDs, and cooldown) and `OnReset()`.

---

## Market, Dataset & Backtest Configuration

- **Engine Commit**: `a0e400c` (`BYTEX 0.11.0`, `.NET 10`)
- **Market / Timeframe**: `bx-market:v2/SIM/BTCUSDT` (Spot, `1`-minute bars aggregated internally to `15`-minute HTF bars)
- **Dataset**: Deterministic synthetic random-walk catalog generated directly by `examples/Bytex.Examples` (`TestData.RandomWalkBars`, default `seed = 7`, `startPrice = 50000`, `10000` bars covering `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z`). No external downloads or subscriptions required.
  - *Note*: `TestData.RandomWalkBars` carries a built-in upward drift (`random.NextDouble() - 0.48`), so long-only trend-following win rates and Sharpe/Sortino ratios on this synthetic benchmark are naturally higher than on unbiased historical data. The run is provided as a deterministic, zero-dependency verification of the strategy and bracket execution mechanics.
- **Venue & Cost Model**: `SIM` (`Cash`, `Netting`), starting balances `100,000 USDT` + `1 BTC`, instrument maker/taker fees `0.10%` / `0.10%` (`MakerTakerFeeModel`), `barExecution = ohlcPath`, `probFillOnLimit = 1.0`, `probSlippage = 0.0`, `fillModelSeed = 42`, `rejectStopOrdersAtMarket = true`, default `FillSizing = AvailableSize` (`BarVolumeShare = 0.10`).

---

## Exact Commands to Build & Reproduce

Run all commands from the repository root:

```bash
# 1. Build the C# strategy plugin assembly into a plugin directory
dotnet build examples/community/zoe-leaf-mtf-ichimoku-bracket/ZoeLeafMtfIchimokuBracket.csproj \
  -c Release \
  -o ./plugins/zoe-leaf-mtf-ichimoku-bracket

# 2. Generate the deterministic 10,000-bar sample catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 3. Run the backtest via the BYTEX CLI
dotnet run --project src/Bytex.Cli -- \
  --plugins ./plugins \
  backtest \
  --config examples/community/zoe-leaf-mtf-ichimoku-bracket/backtest.json \
  --output ./reports
```

The Engine writes `reports/zoe-leaf-mtf-ichimoku-bracket/result.json` (committed verbatim as `result.json` in this directory).

---

## Reproducible Verification Figures

All monetary figures are settled in **USDT** (`BTC` starting and ending balances remain `1.00 BTC`):

| Metric | Value | Currency / Unit |
| --- | ---: | --- |
| Bars processed (`iterations`) | `10,000` | 1-minute bars (~666 closed 15m HTF bars) |
| Faulted strategies / engine warnings | `0` / `0` | count |
| Total orders | `78` | `26` market filled, `21` limit filled / `5` canceled, `5` stopMarket filled / `21` canceled |
| Total fills | `52` | fills (`0` rejected, `0` partial/stranded stops) |
| Closed / open positions | `26` / `0` | positions |
| Win rate (winners / losers) | `80.8%` (`21` / `5`) | percent / count |
| Average trade duration | `04:24:46` | hh:mm:ss |
| Starting balance | `100,000.00` | USDT |
| Final account value (`endingBalance`) | `101,201.1502764` | USDT |
| Net realized PnL | `+1,201.1502764` (`+1.20%`) | USDT |
| Total commissions paid | `295.3277236` | USDT |
| Maximum drawdown | `116.37226685` (`0.11%`) | USDT |
| Sharpe / Sortino ratio | `17.63` / `173.43` | annualized |
| Profit factor / Expectancy | `5.68` / `+46.20` | ratio / USDT per trade |

### Intra-Bar Order Sensitivity & State-Persistence Checks

- **Bar Execution Modes (`ohlcPath` vs `highFirst` vs `lowFirst`)**: all three modes produced identical outcomes (`78` orders, `52` fills, `26` closed positions, `80.8%` win rate, `101,201.15` USDT ending balance, `116.37` USDT max drawdown).
- **State Persistence (`saveState: true`, `loadState: true`)**: verified at runtime with `0` warnings/errors and identical backtest output.
