# Kalman-filter dynamic beta pairs (`khanglvm-kalman-beta-pairs`)

This C# strategy plugin trades beta-neutral (return-hedged) statistical mean reversion between `ETHUSDT-PERP` and `BTCUSDT-PERP` on synchronized 4-hour bars. An online two-state Kalman filter tracks the time-varying log-price hedge ratio and enters when a large spread dislocation turns back toward equilibrium.

## Trading idea

Fixed-ratio crypto pairs rules break down as the ETH/BTC beta drifts across regimes. `OnlineKalmanFilter` tracks the log-price relationship bar by bar:

```text
ln(ETH_t) = alpha_t + beta_t * ln(BTC_t) + eps_t
```

On each synchronized 4-hour bar close:

1. The filter predicts `ln(ETH_t)` from the prior state `(alpha_{t-1}, beta_{t-1})` and prior covariance `P_{t|t-1} = P_{t-1|t-1} + Q`, before incorporating bar `t`.
2. It computes the one-step-ahead residual `e_t = ln(ETH_t) - (alpha_{t-1} + beta_{t-1} * ln(BTC_t))`, variance `S_t = h_t^T P_{t|t-1} h_t + R` with `h_t = [1, ln(BTC_t)]^T`, and standardized score `z_t = e_t / sqrt(S_t)`.
3. It updates the state and covariance with the symmetric Joseph form `P_{t|t} = (I - K_t h_t^T) P_{t|t-1} (I - K_t h_t^T)^T + K_t R K_t^T`.

Because `z_t` is evaluated against `(alpha_{t-1}, beta_{t-1})` before the posterior update, entries use only data available at the close of bar `t`. Because `Q` is small relative to `R`, the filter acts as a slowly adapting regression rather than a white-noise model (post-warmup `z_t` has a lag-1 autocorrelation of 0.86, which is the mean-reversion signal traded here).

## Market and rules

- Markets: `bx-market:v2/SIM/ETHUSDT-PERP` (dependent leg) and `bx-market:v2/SIM/BTCUSDT-PERP` (hedge leg), margin account in USDT, 2x venue leverage limit.
- Input bars: synchronized 4-hour `last` candles (`bx-candle:v2/SIM/<SYMBOL>/hour/4/last/provider`) stamped at bar close (`open + 4h`). `OnBar` evaluates a pair only when both legs share the same `EventTime`.
- Warmup and beta bounds: no entries for the first 60 synchronized bars (10 days) or when `beta` sits outside `[0.35, 2.25]`. Post-warmup `beta` ranged between 1.23 and 1.54 across this dataset, so the BTC hedge leg carries 1.23x to 1.54x the ETH notional (return-hedged rather than equal-dollar).
- Entry (turn confirmation):
  - Long ETH / short BTC when `z_{t-1} <= -2.0`, `z_t > z_{t-1}`, and `z_t < -0.25`.
  - Short ETH / long BTC when `z_{t-1} >= 2.0`, `z_t < z_{t-1}`, and `z_t > 0.25`.
- Exit: flatten both legs when the spread crosses zero (`z_t >= 0.0` for long spread, `z_t <= 0.0` for short spread), hits the z-score stop (`|z_t| >= 4.0`), reaches 60 bars held (10 days), or hits the 2.5% unrealized pair stop (evaluated before commissions).
- Sizing and risk controls:
  - Volatility sizing targets 1.0% of current equity over a `(StopZ - EntryZ) * sqrt(S_t)` move, capped so combined gross notional at entry stays within 80% of equity (`notional_ETH * (1 + beta) <= 0.80 * equity`). Because `R` is fixed at `1e-4`, `sqrt(S_t)` stayed near 1.05% after warmup and the 80% entry cap bound all 32 entries (79.93% to 79.99% of equity at entry; marked-to-market gross notional peaked at 87,094 USDT, or 82.1% of equity, on 2026-10-12).
  - Hedge notional equals `notional_ETH * beta`, rounded to each instrument's `0.001` size increment and checked against minimum quantity and the 20 USDT minimum notional.
  - A 3-bar cooldown follows any stop-loss exit or orphan-leg flatten.
  - A 12% peak-to-trough equity drawdown brake flattens both legs and blocks further entries. If an exit fails to flatten both legs on the first attempt, subsequent bars retry the flatten while `_spreadDirection == 0` or `_drawdownHalted` is set.
  - `GuardOrphanLeg` flattens any remaining single leg when no orders are open and one leg is flat while the other is not.

## Execution and cost assumptions

Entry and exit orders are marketable IOC limit orders (`TimeInForce.Ioc`) priced 10 bps past `bar.Close` (`orderCollarBps: 10`), which fill at `bar.Close` as `LiquiditySide.Taker`.

In Bytex's bar matching engine (`src/Bytex.Backtest/OrderMatchingEngine.cs`), unbounded `Market` orders submitted at bar close take half-wick slippage (`(high - close) / 2` on buys, `(low - close) / 2` on sells). On this 4-hour dataset, that penalty averages 44.6 bps per fill for ETH (median 31.4 bps) and 33.0 bps for BTC (median 23.3 bps). Running this exact strategy with `OrderFactory.Market` instead of `OrderFactory.Limit(..., TimeInForce.Ioc)` turns the 12-month result from +6.47% to -12.69% (22 leg positions, profit factor 0.42, drawdown brake tripped).

By contrast, in these 24/7 perpetual bars the next bar's open differs from the prior bar's close by a median of 0.00 bps (95th percentile 0.06 bps for ETH and 0.02 bps for BTC), so filling at bar close plus an explicit per-fill cost model is a closer fit for liquid ETH/BTC perpetuals. `backtest.json` sets `feeModel.rate = 0.0007` (7 bps per fill, 28 bps per 4-leg round trip) to cover Binance UM Futures VIP0 taker fees (5 bps) plus 2 bps per fill for spread and slippage. Gross P&L is 10,089.35 USDT across 5,177,409.27 USDT of traded notional, so the strategy stays profitable up to about 19.5 bps per fill.

Because Bytex measures `order.slippage` on limit orders against the order's limit price rather than `bar.Close`, `result.json` reports negative per-order slippage (price improvement inside the 10 bps collar). All P&L figures below are net of the 3,624.19 USDT in modeled commissions.

Perpetual funding payments, partial fills, and live order-book depth are not simulated in this bar-only run (listed in `result.json` under `simulation`).

## Parameter selection and sensitivity

Parameters (`processNoiseAlpha = 5e-7`, `processNoiseBeta = 5e-9`, `measurementNoise = 1e-4`, `entryZ = 2.0`, `minTurnZ = 0.25`, `exitZ = 0.0`, `stopZ = 4.0`, `maxHoldBars = 60`) were chosen as round-number defaults for 4-hour ETH/BTC volatility without automated optimization over the sample. Because 89% of the 12-month profit arrived in H2 (+5,784.35 USDT vs +680.82 USDT in H1), the table below checks stability across single-parameter perturbations run through the same Engine binary on the same catalog:

| Run | Pairs | Pair win rate | Pair PF | Leg PF | Net P&L (USDT) | Return | Max DD | Sharpe | Fees (USDT) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Base (`entryZ=2.0`, `R=1e-4`, `7 bps`) | 32 | 75.0% | 2.20 | 1.15 | +6,465.17 | +6.47% | 3.14% | 1.37 | 3,624.19 |
| `entryZ = 1.5` | 51 | 68.6% | 1.60 | 1.08 | +4,932.55 | +4.93% | 3.69% | 0.85 | 5,777.56 |
| `entryZ = 2.5` | 19 | 73.7% | 1.85 | 1.12 | +3,775.86 | +3.78% | 2.76% | 0.93 | 2,119.58 |
| `measurementNoise = 5e-5` | 56 | 60.7% | 1.43 | 1.07 | +3,590.44 | +3.59% | 2.59% | 0.84 | 6,330.04 |
| `measurementNoise = 2e-4` | 17 | 82.4% | 5.38 | 1.34 | +7,391.77 | +7.39% | 2.58% | 1.69 | 1,910.03 |
| `feeModel.rate = 0.0005` (5 bps) | 32 | 78.1% | 2.46 | 1.18 | +7,547.06 | +7.55% | 2.99% | 1.57 | 2,601.69 |
| `feeModel.rate = 0.0010` (10 bps) | 32 | 71.9% | 1.84 | 1.11 | +4,849.50 | +4.85% | 3.38% | 1.06 | 5,138.39 |
| `feeModel.rate = 0.0015` (15 bps) | 32 | 65.6% | 1.34 | 1.05 | +2,231.07 | +2.23% | 3.75% | 0.51 | 7,612.76 |

## Reproduce the run

Prerequisites: .NET 10 SDK, Python 3 (standard library only; use `python` or `py` on Windows instead of `python3`), and network access to `data.binance.vision`. Verified on Engine commit `9a6856b`.

Run all commands from the repository root:

1. Download 12 months (2025-12 through 2026-11) of public Binance UM Futures 4-hour klines, stamp each bar at close time (`open + 4h`), verify SHA-256 digests, and populate `./catalog-kalman`:

```sh
python3 examples/community/khanglvm-kalman-beta-pairs/prepare_data.py ./catalog-kalman
```

Expected output prints 2190 rows per symbol and verifies these close-stamped CSV SHA-256 digests:

- `ETHUSDT`: `a71a69798a2eea27026926e0a592dbe75e0097cad0313c2c0fdb6e3c1c00822c`
- `BTCUSDT`: `eae7d162d4509a84487eb3f3a9914ede2902bfb315c5737a9714e7d8a1ca12e7`

The script refuses a non-empty target directory so repeated runs cannot duplicate bars; pass `--clean` to rebuild an existing catalog.

2. Build the C# strategy plugin into `./plugin-kalman`:

```sh
dotnet build examples/community/khanglvm-kalman-beta-pairs/Khanglvm.KalmanBetaPairs.csproj -c Release -o ./plugin-kalman
```

Expected output finishes with `0 Warning(s)` and `0 Error(s)`.

3. Run the backtest with the compiled plugin:

```sh
dotnet run --project src/Bytex.Cli -- --plugins ./plugin-kalman backtest --config examples/community/khanglvm-kalman-beta-pairs/backtest.json --output ./reports
```

The Engine writes `./reports/khanglvm-kalman-beta-pairs-eth-btc-4h/result.json`. Remove `./catalog-kalman`, `./plugin-kalman`, and `./reports` afterwards if you want a clean working tree.

## Verified backtest figures

Monetary values are in USDT on a 100,000.00 USDT starting balance across 4,380 bar events (2,190 synchronized 4-hour bars from `2025-12-01T04:00:00Z` to `2026-12-01T00:00:00Z`). Running the command twice produced identical orders, fills, positions, and summary metrics.

| Metric | Value | Notes |
| --- | --- | --- |
| Starting balance | 100,000.00 USDT | Margin account (`SIM`) |
| Ending balance | 106,465.17 USDT | Net of 3,624.19 USDT commissions |
| Total realized P&L | +6,465.17 USDT (+6.47%) | 0.00 USDT unrealized |
| Maximum drawdown | 3,181.06 USDT (3.14%) | Peak-to-trough equity |
| Sharpe ratio | 1.37 | From `result.json` |
| Sortino ratio | 2.17 | From `result.json` |
| Leg profit factor | 1.15 | Reported by CLI and `result.json` |
| Orders / fills | 128 / 128 | 0 faulted strategies |
| Leg positions | 64 closed (0 open) | 50.0% leg win rate (32 W / 32 L) |
| Synchronized pair trades | 32 pairs (0 orphan legs) | Grouped by `tsOpened`: 75.0% pair win rate (24 W / 8 L), pair PF 2.20 |
| H1 (before 2026-06-01) | +680.82 USDT | 15 pair trades |
| H2 (from 2026-06-01) | +5,784.35 USDT | 17 pair trades |
| Peak gross notional at entry | 85,342.03 USDT | 79.99% of equity at entry (under 80% cap) |

Leg win rate (50.0%) and leg profit factor (1.15) evaluate each instrument independently, where one leg of a hedged pair often loses while the opposing leg gains more. Grouping closed legs by `tsOpened` gives the 32 combined pair trades (75.0% win rate, 2.20 pair profit factor).

## Files

- `Khanglvm.KalmanBetaPairs.csproj`: plugin project referencing `src/Bytex.Core/Bytex.Core.csproj`.
- `KalmanBetaPairsPlugin.cs`: `IPlugin` entrypoint (`khanglvm.kalman-beta-pairs`, version `1.0.0`).
- `OnlineKalmanFilter.cs`: two-state online Kalman filter with Joseph-form covariance update.
- `KalmanBetaPairs.cs`: synchronized two-leg pairs strategy, volatility sizing, and risk controls.
- `prepare_data.py`: downloads public `data.binance.vision` 4-hour bars, stamps close times, checks SHA-256 digests, and populates `./catalog-kalman`.
- `backtest.json`: Engine backtest configuration (`fillModelSeed: 42`, `feeModel.rate: 0.0007`).
- `result.json`: Engine JSON output from the command above.

## AI assistance disclosure

AI coding assistance was used during strategy design, sensitivity checks, C# plugin implementation, and documentation drafting. All backtest runs, checksums, and build checks were executed locally against the Engine on commit `9a6856b`.
