# Keltner ADX Trend Expansion (`qqeopp-keltner-adx-trend`)

A version 2 BYTEX strategy document that enters long breakouts above an ATR-scaled Keltner Channel only when ADX confirms directional trend strength, RSI is not exhausted, daily realized loss is within limit, and no post-loss cooldown is active.

## Trading Idea

Standard moving-average crossover strategies suffer heavy whipsaw and commission drag in choppy regimes. This strategy combines volatility-channel breakout detection with directional regime filtering and layered risk controls:

- **Market**: `bx-market:v2/SIM/BTCUSDT` (spot, 1-minute provider bars `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Indicators**:
  - `ind.keltner` (`kcPeriod = 20`, `kcMult = 1.5`, `kcAtr = 10`) — dynamic volatility envelope around the 20-bar EMA.
  - `ind.adx` (`adxPeriod = 14`) — Wilder ADX, `+DI`, and `-DI` to distinguish sustained trend expansion from noise.
  - `ind.rsi` (`period = 14`) — momentum ceiling to avoid chasing overextended spikes.
  - `ind.atr` (`period = 14`) — stop-distance volatility buffer.
- **Entry conditions** (all evaluated on confirmed bar close in the `entry` phase):
  1. `bars:close` crosses above `kc:upper` (`cond.cross`, `confirm = barClose`).
  2. `adx:value > 20` (`adxMin`) — trend strength filter.
  3. `adx:plusDi > adx:minusDi` — bullish directional dominance.
  4. `rsi:value < 75` (`rsiCap`) — avoids exhausted entries.
  5. `risk.cooldown` (`cooldownBars = 15`, `afterAnyClose = false`) — pauses new entries for 15 bars after a losing trade.
  6. `risk.dailyLoss` (`limit = 2`, `unit = percentOfBalance`) — halts new entries if UTC daily realized loss reaches 2% of free quote balance.
- **Position sizing**:
  - `riskPercent` sizing targeting `0.5%` of account balance risked to the stop anchor (`kc:middle`), bounded by a hard ceiling of `maxPercentOfBalance = 5%` (~50,000 USDT max notional) so tight channels never over-allocate or outsize available bar liquidity.
- **Exit & risk management** (`risk.exit`, active in the `manage` phase after `buy:filled` until `protect:closed`):
  - **Protective stop**: anchored at `kc:middle` minus `1.0 × ATR(14)`.
  - **Profit target**: `2.5R` multiple of initial entry-to-stop risk.
  - **Trailing stop**: moves to breakeven (`0%` lock-in above entry) once unrealized profit reaches `1.0R`.
  - **Time stop**: closes the position after `120` bars (2 hours on 1-minute bars) if neither stop nor target has filled.

## Dataset & Reproducibility

- **Engine commit**: `a0e400c` (`BYTEX 0.11.0`, .NET 10 SDK `10.0.405`).
- **Dataset**: Generated deterministically using the repository's built-in sample catalog generator (`examples/Bytex.Examples`), which creates `bx-market:v2/SIM/BTCUSDT` and `5,000` synthetic 1-minute random-walk bars (`seed = 7`, `startPrice = 50000`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, 0.1% maker/taker fees).
- **Starting balances**: `1000000 USDT`, `10 BTC` on `SIM` (`cash` account).
- **Parameter overrides**: None (all default parameter values in `strategy.json`).

### Exact commands to validate and reproduce

Run from the repository root:

```bash
# 1. Generate the deterministic 5,000-bar sample catalog (seed 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document against both schema/graph rules and the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qqeopp-keltner-adx-trend/strategy.json \
  --catalog ./catalog

# 3. Run the backtest configuration
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/qqeopp-keltner-adx-trend/backtest.json \
  --output ./reports
```

The engine writes `reports/qqeopp-keltner-adx-trend/result.json` and `reports/qqeopp-keltner-adx-trend/summary.txt`. Re-running produces identical fills, orders, positions, equity curves, and financial metrics (only wall-clock `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Reported Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | ---: | --- |
| Period | `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` | 5,000 1-minute bars |
| Total orders | `98` | Market entries + stop/target/time-stop exits |
| Total fills | `120` | Includes partial fills bounded by bar volume |
| Positions | `26` (`25` closed, `1` open at end) | Long-only spot |
| Win rate (closed) | `48.0%` | 12 winners, 13 losers |
| Starting USDT balance | `1,000,000.00` | USDT (plus `10.00 BTC`) |
| Ending USDT balance | `967,698.62` | USDT (`10.56638 BTC` holding 1 open position) |
| Realized PnL | `+419.11` | USDT (`419.10748483 USDT`) |
| Unrealized PnL | `-139.99` | USDT (`-139.98648080 USDT`) |
| Total PnL | `+279.12` (`+0.03%`) | USDT net of fees (`279.12100403 USDT`) |
| Total commissions | `2,571.62` | USDT (`2571.61578135 USDT`, 10 bps taker) |
| Max drawdown | `1,259.30` (`0.13%`) | USDT (`1259.30132201 USDT`) |
| Sharpe / Sortino | `0.93` / `1.80` | `0.9269` / `1.8000` |
| Profit factor | `1.19` | `1.1904` |
| Expectancy | `+22.16` | USDT per closed trade (`22.1628 USDT`) |
