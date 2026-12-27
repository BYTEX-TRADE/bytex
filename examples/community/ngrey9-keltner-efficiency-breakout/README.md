# Keltner Efficiency Regime Breakout (C# Plugin Strategy)

An original C# plugin strategy for the BYTEX trading engine implementing a long-only volatility-expansion breakout with an exact-`decimal` Kaufman-style directional Efficiency Ratio regime filter, macro EMA trend alignment, ATR-calibrated fractional risk sizing, a ratcheting Chandelier trailing stop, loss-triggered cooldown, and a UTC daily realized-loss circuit breaker.

## Trading Thesis

Breakout systems on short-horizon crypto candles suffer from whipsaw fills during mean-reverting chop. This strategy requires three independent conditions to align before committing capital:

1. **Volatility Breakout (`KeltnerChannel`):** The bar close exceeds the upper Keltner band (`EMA(30) + 2.0 * ATR(20)` on typical price `(H + L + C) / 3`).
2. **Directional Efficiency Regime (`ER`):** A rolling exact-`decimal` Efficiency Ratio over the last `16` bars (`|Close[t] - Close[t-16]| / sum(|Close[i] - Close[i-1]|)`) must be at least `0.40`, filtering out noisy range expansions where price travels far without net directional progress.
3. **Macro Trend Alignment (`EMA(80)`):** Bar close is above the 80-bar EMA and the EMA slope is strictly positive (`EMA[t] > EMA[t-1]`).

## Market, Timeframe & Execution Model

- **Market:** `bx-market:v2/SIM/BTCUSDT` (cash spot account, netting OMS)
- **Candle Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (`10,000` 1-minute bars generated deterministically by `Bytex.Examples` `write-sample-catalog`, spanning `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z`)
- **Starting Balance:** `100,000 USDT` (`0 BTC`)
- **Execution & Fees:** Simulated `SIM` cash venue with `ohlcPath` bar execution and default instrument maker/taker fees (`0.10%` per side)
- **Arithmetic:** 100% exact `decimal` throughout indicator state, sizing, stop/target levels, and daily loss tracking (zero `double` or `float`).

## Entry, Exit, Sizing & Risk Rules

- **Position Sizing:** On every entry signal, the strategy computes:
  - Risk budget: `1.25%` of free `USDT` balance divided by initial stop distance (`3.0 * ATR(20)`).
  - Allocation cap: `25.0%` of free `USDT` balance divided by bar close.
  - Order quantity: `min(riskBasedQty, allocationCapQty)` quantized with `instrument.MakeQuantity(...)` and verified against `MinQuantity` and `MinNotional`.
- **Exit Management (while net long):**
  - **Initial Stop & Ratcheting Chandelier Trail:** Initialized at `entry - 3.0 * ATR(20)` and monotonically raised to `max(activeStop, peakHigh - 2.5 * ATR(20))` on each bar close. Exits with reduce-only market sell (`exit:stop`) when `close <= activeStop`.
  - **Take Profit:** Exits (`exit:target`) when `close >= entry + 6.0 * ATR(20)`.
  - **Regime Breakdown:** After at least `10` bars held, exits (`exit:channel`) if `close < Keltner.Middle` while `ER < 0.20` (half of `MinEfficiencyRatio`).
- **Portfolio Risk Guards:**
  - **Loss Cooldown:** After any closed position with negative realized PnL, new entries pause for `20` bars.
  - **UTC Daily Loss Circuit Breaker:** Tracks realized PnL per UTC calendar day against start-of-day free `USDT` equity; pauses new entries for the remainder of the UTC day if realized loss reaches `3.0%`.

## Files Included

| File | Purpose |
| --- | --- |
| `Ngrey9KeltnerEfficiency.csproj` | .NET 10 class library referencing `Bytex.Core` and `Bytex.Indicators` |
| `KeltnerEfficiencyConfig.cs` | Typed `StrategyConfig` record with explicit validation rules |
| `KeltnerEfficiencyBreakoutStrategy.cs` | Compiled `Strategy<KeltnerEfficiencyConfig>` implementation |
| `KeltnerEfficiencyPlugin.cs` | `IPlugin` + `IStrategyProvider` (`ngrey9.keltner-efficiency-breakout`) entry point |
| `backtest.json` | Runnable CLI backtest configuration |
| `result.json` | Saved Engine JSON output from the exact commands below |

## Reproducing the Backtest

Verified on BYTEX Engine `1.0.1` (commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`) with .NET 10 SDK.

From the repository root:

```sh
# 1. Build the C# strategy plugin into a clean plugin directory
dotnet build examples/community/ngrey9-keltner-efficiency-breakout/Ngrey9KeltnerEfficiency.csproj -c Release -o ./artifacts/ngrey9-keltner-efficiency-breakout

# 2. Generate the deterministic 10,000-bar BTCUSDT 1m sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 3. Run the backtest through the BYTEX CLI with --plugins
dotnet run --project src/Bytex.Cli -- --plugins ./artifacts/ngrey9-keltner-efficiency-breakout backtest --config examples/community/ngrey9-keltner-efficiency-breakout/backtest.json --output ./reports
```

The CLI writes `./reports/ngrey9-keltner-efficiency-breakout/result.json`. Re-running step 3 reproduces identical `totalOrders`, `totalPositions`, `trades`, `currencies`, `orders`, `fills`, `positions`, and `equityCurves`.

## Reported Figures (`result.json`)

| Metric | Value | Currency / Unit |
| --- | --- | --- |
| Window | `2025-01-01T00:01:00Z` -> `2025-01-07T22:40:00Z` | `10,000` 1m bars |
| Starting Balance | `100,000.00` | `USDT` |
| Ending Balance | `97,264.656074` | `USDT` |
| Net Realized PnL | `-2,735.343926` (`-2.74%`) | `USDT` |
| Total Commissions | `3,056.63574689` (`0.10%`/side SIM taker) | `USDT` |
| Gross PnL (Before Fees) | `+321.29182089` | `USDT` |
| Maximum Drawdown | `2,839.62450477` (`2.84%`) | `USDT` |
| Total Orders / Fills | `124` filled orders / `165` fills (`0` rejected, `0` canceled) | count |
| Closed Positions | `62` (`13` winners / `49` losers, `0` open) | count |
| Average Winner / Loser | `+84.11` / `-78.14` | `USDT` |
| Largest Winner / Loser | `+185.72` / `-142.76` | `USDT` |
| Average Hold Duration | `1,660.65` (`00:27:40.65`) | seconds |
| Faulted Strategies | `0` | count |

> Note: On the zero-drift synthetic random-walk sample dataset (`TestData.RandomWalkBars`), the breakout logic produces positive gross trade expectancy (`+321.29 USDT` gross PnL and positive winner/loser skew `+84.11` vs `-78.14 USDT`), while net PnL (`-2,735.34 USDT`) reflects the `3,056.64 USDT` in simulated 10 bps taker fees across `62` round-trip positions. No curve-fitting or lookahead is used.
