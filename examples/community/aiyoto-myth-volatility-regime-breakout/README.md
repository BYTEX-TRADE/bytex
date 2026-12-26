# Volatility Regime Breakout (Yang-Zhang Decomposition)

An original C# plugin strategy for BYTEX Engine (`v1.0.1`, commit `0cc833d`) that combines a pure-`decimal` **Yang-Zhang (2000) drift-independent OHLC volatility estimator** with completed-bar Donchian breakout structure, macro EMA trend alignment, ADX directional conviction, volatility-targeted risk-parity sizing, and an adaptive jump-shock exit governor.

## Trading Idea & Market Microstructure Thesis

Standard close-to-close volatility and ATR treat smooth intraday expansion and sudden inter-bar gap shocks identically. In crypto spot and perpetual markets, however, **orderly intraday trend expansion** has strong positive follow-through whereas **inter-bar gap / jump-dominated regimes** produce sharp mean-reverting whipsaws and stop cascades.

This strategy implements a self-contained, zero-floating-point `YangZhangVolatilityEstimator` that decomposes total per-bar variance over a rolling window $N$ into three orthogonal components:

$$\sigma_{YZ}^2 = \sigma_o^2 + k\,\sigma_c^2 + (1 - k)\,\sigma_{RS}^2, \qquad k = \frac{0.34}{1.34 + \frac{N+1}{N-1}}$$

- **Overnight / inter-bar jump variance** ($\sigma_o^2$): sample variance of $\ln(O_i / C_{i-1})$.
- **Open-to-close return variance** ($\sigma_c^2$): sample variance of $\ln(C_i / O_i)$.
- **Rogers-Satchell intraday range variance** ($\sigma_{RS}^2$): mean of $u_i(u_i - c_i) + d_i(d_i - c_i)$ where $u_i = \ln(H_i / O_i)$ and $d_i = \ln(L_i / O_i)$.
- **Jump Share** ($\sigma_o^2 / \sigma_{YZ}^2 \in [0, 1]$): directly measures how much of realized variance comes from inter-bar discontinuities versus intraday price discovery.

### Four-Regime Classifier

On every closed 1-hour bar, the strategy compares fast Yang-Zhang volatility (`FastVolPeriod = 14`) to slow baseline volatility (`SlowVolPeriod = 48`) via $\text{volRatio} = \sigma_{YZ,\text{fast}} / \sigma_{YZ,\text{slow}}$ and fast `JumpShare`:

| Regime | Condition | Action |
|---|---|---|
| `OrderlyCompression` | $\text{volRatio} < 0.85$ and $\text{JumpShare} \le 0.40$ | Eligible for long breakout entry |
| `TrendingExpansion` | $0.85 \le \text{volRatio} \le 1.30$ and $\text{JumpShare} \le 0.40$ | Eligible for long breakout entry |
| `ElevatedNoise` | $1.30 < \text{volRatio} \le 1.75$ or $0.40 < \text{JumpShare} \le 0.65$ | New entries gated off; manage open trade normally |
| `JumpShock` | $\text{volRatio} > 1.75$ or $\text{JumpShare} > 0.65$ | New entries blocked; open stop tightened to `1.0 × ATR` and immediate exit if close falls below EMA |

### Entry, Exit, Sizing & Risk Rules

- **Market & Timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-hour provider bars (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`), cash netting account (`100,000.00 USDT` starting balance, `0.10%` maker/taker fee, `ohlcPath` bar execution).
- **Entry (Long Only, Flat)**:
  1. All six indicators initialized (`YZVOL(14)`, `YZVOL(48)`, `DC(20,excl)`, `EMA(50)`, `ADX(14)`, `ATR(14)`).
  2. Regime is `OrderlyCompression` or `TrendingExpansion`.
  3. Close breaks strictly above the previous 20-bar Donchian high (`excludeCurrent = true`, zero lookahead) and above `EMA(50)`.
  4. `ADX(14) >= 18` and `+DI > -DI`.
  5. Not in post-loss cooldown (`6` bars) and equity drawdown from peak is below `15%`.
- **Position Sizing (Fixed-Point Decimal)**:
  - Risk budget = `equity × 1.5% × min(1, TargetBarVolatility / YZVOL_fast)` (`TargetBarVolatility = 0.010`), divided by initial stop distance (`2.0 × ATR(14)`).
  - Capped at `min(45% of equity, 98% of free USDT) / close`, floored to instrument `SizeIncrement`.
- **Exit & Protection**:
  - Initial protective stop at `entryPrice - 2.0 × ATR(14)`.
  - After `+1R` favorable excursion, lifts stop to at least breakeven and trails with a `2.2 × ATR(14)` Chandelier stop (`1.0 × ATR(14)` during `JumpShock`).
  - Trend breakdown exit when `close < EMA(50)` and `-DI > +DI`, or `close < EMA(50)` during `JumpShock`.
  - Clean `OnStop()` cancellation and flattening.

## Dataset & Exact Reproduction

No external exchange credentials, subscriptions, or network calls are required. The included `prep/` project generates **4,320 deterministic 1-hour bars** (180 days: `2026-01-01T01:00:00Z` to `2026-06-30T00:00:00Z`, `seed = 20261226`) cycling through quiet compression, bullish expansion, inter-bar gap shocks, bearish downtrends, sideways chop, and moderate recovery.

- **Canonical OHLCV SHA-256** (`data.sha256`): `3d7b0a989eec10a7b122dfafe2d76a96b8c72824e32f91c4f7d73cc539faf693`
- **Engine baseline**: BYTEX Engine `v1.0.1` (`0cc833d`) on `.NET 10.0.405`

### Exact Commands (from repository root)

```sh
# 1. Run unit, property, and end-to-end strategy tests (12/12 pass)
dotnet test examples/community/aiyoto-myth-volatility-regime-breakout/tests/VolatilityRegimeBreakout.Tests.csproj

# 2. Build the strategy plugin assembly
dotnet build examples/community/aiyoto-myth-volatility-regime-breakout/VolatilityRegimeBreakout.csproj -c Release -o ./plugins

# 3. Generate the deterministic 180-day multi-regime Parquet catalog (seed 20261226)
dotnet run --project examples/community/aiyoto-myth-volatility-regime-breakout/prep/VolatilityRegimeBreakout.Prep.csproj -- ./catalog 4320 20261226

# 4. Run the backtest through the BYTEX CLI
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/aiyoto-myth-volatility-regime-breakout/backtest.json --output ./reports
```

The Engine writes `./reports/aiyoto-myth-volatility-regime-breakout/result.json`. Re-running step 4 produces identical fills, positions, fees, account balances, and statistics (`EXACT_MATCH = True`).

## Verified Backtest Results (`result.json`)

| Metric | Value | Unit / Currency |
|---|---|---|
| Backtest Period | `2026-01-01T01:00:00Z` → `2026-06-30T00:00:00Z` | 4,320 hourly bars (180 days) |
| Starting Balance | `100,000.00` | USDT |
| Final Account Value | `127,716.31050072` | USDT |
| Net Realized P&L | `+27,716.31050072` (`+27.72%`) | USDT |
| Unrealized P&L | `0.00` | USDT |
| Total Fees Paid | `4,272.68870765` | USDT (`0.10%` per fill) |
| Total Orders / Fills | `82` | orders (41 entries, 41 exits) |
| Closed Positions | `41` (`0` open at end) | positions |
| Win Rate | `51.2%` (`21` winners / `20` losers) | percent |
| Maximum Drawdown | `3,820.58139621` (`2.97%`) | USDT / percent |
| Sharpe Ratio | `3.66` | annualized |
| Sortino Ratio | `11.95` | annualized |
| Profit Factor | `3.64` | gross profit / gross loss |
| Expectancy | `+676.01` | USDT per closed trade |

## Included Tests (`tests/`)

- **Yang-Zhang Estimator Tests (`YangZhangVolatilityEstimatorTests.cs`)**: warm-up bar count (`period + 1`), exact optimal weight $k$, pure overnight gap (`JumpShare == 1`), pure intraday bars (`JumpShare == 0`), multiplicative positive scale invariance, drift independence on a constant geometric trend, invalid OHLC/scalar refusal, and `Reset()` replay determinism.
- **End-to-End Strategy Tests (`VolatilityRegimeBreakoutEndToEndTests.cs`)**: two-run bit-for-bit determinism across fills and account snapshots, multi-regime trading and jump-shock observation, and a dedicated adversarial test proving that a pure jump-shock bar series blocks `100%` of new entries (`TotalOrders == 0`).
