# Supertrend + ADX Regime Donchian Breakout

**Author:** `pismo158-cloud`  
**Strategy ID:** `pismo158-cloud-supertrend-adx-breakout`  
**Engine version / commit:** `9a6856b11a0cf7aad80eb03e0866953200437563` (.NET SDK 10.0.405, Linux x64)

## Trading Idea

A long-only volatility breakout strategy designed to avoid whipsaws in choppy markets by combining four independent entry gates with volatility-scaled position sizing and structured exit management:

1. **Volatility Breakout (`ind.donchian`, `cond.cross`)**: Close crosses above the prior `donchianPeriod`-bar (default `20`, `excludeCurrent: true`) Donchian upper channel, confirmed on bar close.
2. **Trend Regime Filter (`ind.adx`, `cond.compare`)**: `ADX(14) > 22` ensures a directional regime is present before taking breakouts.
3. **Macro Trend Alignment (`ind.supertrend`, `cond.compare`)**: `Supertrend(10, 3.0)` direction is bullish (`> 0`).
4. **Post-Close Cooldown (`risk.cooldown`)**: Enforces a `5`-bar cooldown after any position close to reduce consecutive stop-out churn.

### Market, Timeframe & Risk Rules

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (synthetic deterministic 1-minute bars from `Bytex.Examples write-sample-catalog`, 5,000 bars, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`).
- **Position Sizing (`act.order`):** Market buy, `onlyWhenFlat: true`, sized via `riskPercent = 1.0%` using `dc:lower` as the initial stop reference and `ATR(14)`.
- **Exit & Protection (`risk.exit`):**
  - Initial stop anchored at `dc:lower` with `1.5 × ATR(14)` buffer.
  - Take-profit target at `2.5R`.
  - Trailing stop moves to breakeven after `+1.0R`.
  - Time stop after `180` bars (3 hours on 1-minute bars).
- **Phases:** `entry` (evaluates all 4 gates) transitions to `manage` on `buy:filled`, and returns to `entry` on `protect:closed`.

## Reproduce the Run

Run from the repository root (`BYTEX-TRADE/bytex` at commit `9a6856b11a0cf7aad80eb03e0866953200437563`):

```sh
# 1. Build the solution
dotnet build --configuration Release

# 2. Generate the deterministic 5,000-bar sample catalog (SIM/BTCUSDT, 1-minute bars)
dotnet run --configuration Release --no-build --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Validate the strategy document against schema, semantics, and the catalog
dotnet run --configuration Release --no-build --project src/Bytex.Cli -- documents validate \
  --document examples/community/pismo158-cloud-supertrend-adx-breakout/strategy.json \
  --catalog ./catalog

# 4. Run the backtest
dotnet run --configuration Release --no-build --project src/Bytex.Cli -- backtest \
  --config examples/community/pismo158-cloud-supertrend-adx-breakout/backtest.json \
  --output ./reports
```

The engine writes `./reports/pismo158-cloud-supertrend-adx-breakout/result.json`. Re-running produces identical trading metrics (only wall-clock timestamps `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Verified Backtest Figures (`result.json`)

- **Period:** `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (5,000 bars)
- **Starting Balances:** `1,000,000.00 USDT`, `10.00 BTC` (SIM cash account)
- **Orders:** `66`
- **Positions:** `18` (`17` closed, `1` open at end of window)
- **Win Rate:** `70.6%` (`12` winners, `5` losers)
- **Realized PnL (USDT):** `+36,727.58567270 USDT`
- **Total PnL (USDT):** `+35,929.04240803 USDT` (`+3.59%`, unrealized `-798.54326467 USDT`)
- **Commissions / Fees (USDT):** `35,243.37242278 USDT`
- **Maximum Drawdown (USDT):** `22,055.25349209 USDT` (`2.20%`)
- **Sharpe / Sortino / Profit Factor:** `5.86` / `15.43` / `1.97`
- **Expectancy:** `+2,221.01 USDT` per closed position
- **Ending Balances:** `7,190.86881203 USDT`, `27.8836 BTC` (1 open long position carried into close of window)
