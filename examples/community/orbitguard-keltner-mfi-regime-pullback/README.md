# Keltner MFI Regime Pullback

**Author:** OrbitGuard Labs (`Ydalvxyz`)  
**Format:** BYTEX V2 Strategy Document (`strategy.json`)

## Idea

This is a long-only trend-regime pullback strategy designed to capture continuation moves after a controlled mean-reversion dip, while avoiding choppy sideways regimes and overbought chases.

A long entry triggers on bar close only when **all four signal conditions** and **both risk governors** pass simultaneously:

1. **Pullback reclaim (`cond.cross`):** Bar close crosses back above the 20-bar Keltner Channel midline (`EMA(20)`).
2. **Macro trend alignment (`ind.linreg`):** 30-bar Linear Regression slope is strictly positive (`slope > 0`).
3. **Trend strength filter (`ind.adx`):** 14-bar ADX is strictly above `18`, filtering out low-directional chop.
4. **Volume-flow quality (`ind.mfi`):** 14-bar Money Flow Index is below `65`, avoiding late entries into volume-exhausted spikes.
5. **Post-loss cooldown (`risk.cooldown`):** Enforces a `10`-bar pause after any losing trade (`afterAnyClose: false`).
6. **Daily loss circuit breaker (`risk.dailyLoss`):** Halts new entries for the remainder of the UTC day if realized daily loss reaches `2%` of free quote balance.

## Market & Timeframe

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (generalizes to any liquid spot or perpetual pair)
- **Timeframe:** 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Validation:** Passes `bytex documents validate` with `0` warnings in both `backtest` (with catalog) and `live` modes.

## Risk & Exit Rules

- **Position sizing:** `riskPercent` mode risking `0.5%` of equity per trade against the initial stop distance (`onlyWhenFlat: true`).
- **Initial stop-loss:** Anchored to the Keltner Channel lower band (`kc:lower`) minus `0.5 × ATR(14)`.
- **Profit target:** `2.5R` multiple of initial risk.
- **Breakeven trail:** Automatically moves stop to breakeven after reaching `1.2R` unrealized profit.
- **Time stop:** Exits stagnant positions after `90` bars (`timeStopBars: 90`).
- **State machine:** Explicit two-phase graph (`entry` -> `manage` on `buy:filled`, returning to `entry` on `protect:closed`).

## Parameters

| Parameter | Default | Description |
|---|---:|---|
| `kcPeriod` | `20` | Keltner Channel EMA period |
| `kcMult` | `1.5` | Keltner Channel ATR band multiplier |
| `atrPeriod` | `14` | ATR period for Keltner bands and stop buffer |
| `linregPeriod` | `30` | Linear Regression slope period |
| `adxPeriod` | `14` | ADX trend-strength period |
| `adxMin` | `18` | Minimum ADX threshold |
| `mfiPeriod` | `14` | Money Flow Index period |
| `mfiMax` | `65` | Maximum MFI threshold at entry |
| `stopAtrOffset` | `0.5` | Stop buffer below Keltner lower band (in ATR) |
| `targetR` | `2.5` | Take-profit multiple in R |
| `trailAfterR` | `1.2` | Move stop to breakeven after R |
| `timeStopBars` | `90` | Maximum holding duration in bars |
| `riskPct` | `0.5` | Equity risked per trade (%) |
| `cooldownBars` | `10` | Cooldown bars after a losing trade |
| `dailyLossPct` | `2` | Daily loss circuit breaker (% of free balance) |

## Reproducing the Backtest

From the repository root:

```bash
# 1. Generate the deterministic 5,000-bar BTCUSDT sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog

# 2. Validate the strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/orbitguard-keltner-mfi-regime-pullback/strategy.json \
  --catalog ./catalog

# 3. Run the reproducible backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/orbitguard-keltner-mfi-regime-pullback/backtest.json
```

## Observed Backtest Result (Engine 1.0.1)

Verified across two consecutive runs: `orders.csv`, `fills.csv`, and `positions.csv` are byte-for-byte identical. Full summary metrics are saved in `result.json`.

| Metric | Value |
|---|---:|
| Period | `2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z` (5,000 bars) |
| Faulted strategies | `0` |
| Orders / Fills | `96` orders / `1,822` fills |
| Positions | `29` total (`28` closed, `1` open at final bar) |
| Win rate | `42.9%` (`12` winners / `16` losers) |
| Avg trade duration | `01:24:23.5714285` |
| Starting balances | `1,000,000.00 USDT`, `10.00 BTC` |
| Ending balances | `521,365.24661649 USDT`, `18.162919 BTC` (1 open position of 8.162919 BTC) |
| Total PnL (USDT) | `-9,070.10290642 USDT` (`-0.91%`; realized `-9,249.32151984`, unrealized `+179.21861342`) |
| Commissions (USDT) | `56,799.45424478 USDT` |
| Max drawdown (USDT) | `23,117.53264739 USDT` (`2.31%`) |
| Profit factor | `0.83` |

*Note: On the synthetic 1-minute random-walk catalog (`TestData.RandomWalkBars`), gross trading edge is near zero while taker fees dominate on high-frequency 1m bars. The risk governors keep maximum drawdown contained at `2.31%` across 29 positions.*
