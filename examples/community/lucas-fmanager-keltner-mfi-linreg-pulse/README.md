# Keltner-MFI-LinReg Quality Impulse (`lucas-fmanager-keltner-mfi-linreg-pulse`)

## Trading Idea & Regime Logic

Standard volatility-channel breakout strategies frequently buy into choppy range expansions or volume-exhausted blow-offs that immediately mean-revert under exchange fee drag. **Keltner-MFI-LinReg Quality Impulse** is a Version 2 Bytex strategy document that requires **four orthogonal quantitative regimes** to align at bar close before opening a long impulse trade:

1. **Volatility Envelope Breakout (`ind.keltner` + `cond.cross`)**: Close crosses above the upper Keltner Channel (`EMA(30) + 1.60 × ATR(10)`), confirmed strictly on completed bar close (`confirm = "barClose"`).
2. **Least-Squares Trend Coherence (`ind.linreg`)**: 30-bar ordinary-least-squares linear regression must exhibit positive slope (`slope > 0`) **and** structural goodness-of-fit (`rSquared >= 0.35`), rejecting erratic spike bars that lack linear trend persistence.
3. **Directional Movement Dominance (`ind.adx`)**: Wilder `+DI > -DI` (`period = 14`), confirming buyers control directional range expansion.
4. **Volume-Weighted Inflow without Climax Exhaustion (`ind.mfi`)**: 14-bar Money Flow Index must sit inside `(52, 82)` — confirming net dollar-volume buying participation while blocking entries during overbought (`>= 82`) exhaustion peaks.

## Market, Timeframe & Risk Rules

- **Market & Instrument**: `bx-market:v2/SIM/BTCUSDT` (spot `BTC/USDT` cash account, simulated book-depth partial fills + `0.10%` maker/taker commissions from `Bytex.Examples.TestData.BtcUsdt`).
- **Candle Series**: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (`1-minute` last-trade bars).
- **Position Sizing (`act.order`)**: Risk-fractional (`sizing.mode = "riskPercent"`, `0.15%` of `USDT` balance per trade, `onlyWhenFlat = true`), anchored to the protective stop distance so noisy high-ATR regimes automatically trade smaller BTC size.
- **Multi-Stage Protective Exit (`risk.exit`)**:
  - **Initial Stop**: Anchored to Keltner middle (`EMA(30)`) minus `1.8 × ATR(14)`.
  - **Profit Target**: `3.0 R` (`3.0×` initial stop distance).
  - **Dynamic ATR Trail**: Activates at `+1.0 R` (`afterR = "1"`) and trails `1.5 × ATR(14)` behind bar closes (`to = "atr"`), never loosening.
  - **Stagnation Time Stop**: Closes any open trade after `180` bars (`3 hours`) so capital does not remain tied up in sideways drift.
- **Phase Discipline**: Two explicit phases (`entry` -> `manage` on `buy:filled`, `manage` -> `entry` on `protect:closed`) ensure entry conditions are evaluated only while flat.

## Reproducing the Exact Run & Reported Figures

 Tested on Engine commit `67b3e103043476a0490bb7afa146ec9ac339b116` (`.NET 10.0.405`). The input dataset is the Engine's built-in deterministic random-walk generator (`Bytex.Examples.TestData.RandomWalkBars`, default seed `7`, `startPrice = 50000`, `5000` 1-minute bars from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`).

From the **repository root**, run:

```sh
# 1. Generate the deterministic 5,000-bar BTCUSDT catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the v2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lucas-fmanager-keltner-mfi-linreg-pulse/strategy.json \
  --catalog ./catalog

# 3. Execute the backtest configuration
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lucas-fmanager-keltner-mfi-linreg-pulse/backtest.json \
  --output ./reports
```

The validator prints `Keltner-MFI-LinReg Quality Impulse: valid (0 warnings)` and the backtest writes `reports/lucas-fmanager-keltner-mfi-linreg-pulse/result.json` matching the submitted `result.json`:

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Period | `2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z` | `5,000` 1-minute bars |
| Starting Balances | `1,000,000.00 USDT`, `10.00 BTC` | Simulated cash account `SIM-001` |
| Total Orders / Fills | `76` orders / `845` fills | Book-depth & 10% bar-volume participation |
| Closed Positions | `23` (`14` winners, `9` losers, `0` open) | **Win rate: `60.9%`** |
| Ending Balance (`USDT`) | **`1,003,601.11046333 USDT`** | Ending `BTC`: `10.00000000 BTC` |
| Realized Net PnL (`USDT`) | **`+3,601.11046333 USDT` (`+0.36%`)** | Net of **`26,170.07686977 USDT`** commissions |
| Max Drawdown (`USDT`) | **`17,049.52970105 USDT` (`1.70%`)** | Profit factor `1.13`, Expectancy `+156.57 USDT` |
| Risk-Adjusted Ratios | **Sharpe `1.20` · Sortino `1.93`** | Avg holding duration `01:56:33.9130434` |
