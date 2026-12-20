# Ichimoku Cloud + CMO Breakout (`ironcodetrade-ichimoku-cmo-breakout`)

## Trading idea

Trend-following breakout strategy on 1-minute `SIM/BTCUSDT` spot bars using the Engine's version 2 JSON strategy document format:

- **Entry (long only, when flat):**
  1. Bar close crosses above the Ichimoku Cloud top (`ind.ichimoku`, `9/26/52`) confirmed on bar close.
  2. Tenkan-sen (`conversion`) is above Kijun-sen (`base`), confirming short-term bullish structure.
  3. Chande Momentum Oscillator (`ind.cmo`, period `14`) is above `15`, filtering weak breakouts.
- **Position sizing & risk rules:**
  - Risk-based sizing: `1.0%` of account equity per trade (`riskPercent`) anchored to `ind.atr(14)`.
  - Protective stop-loss at `2.0 * ATR(14)` below entry.
  - Take-profit target at `2.5R`.
  - Trailing stop moves to breakeven after `+1.0R`.
  - Time stop after `180` bars (3 hours) if neither stop nor target is hit.

## Reproduce the run

Tested on Engine commit `a0e400c` (`.NET 10.0.405`).

1. Generate the deterministic 5,000-bar sample catalog from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
```

2. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/ironcodetrade-ichimoku-cmo-breakout/strategy.json --catalog ./catalog
```

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/ironcodetrade-ichimoku-cmo-breakout/backtest.json --output ./reports
```

## Verified results (`result.json`)

- **Dataset:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` — 5,000 deterministic 1-minute bars (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`), starting balances `1,000,000 USDT` and `10 BTC`.
- **Positions:** 21 total (20 closed, 1 open), 377 orders, 1,320 fills.
- **Win rate:** 60.0% (12 winners, 8 losers).
- **Total PnL (USDT):** `+9,511.84 USDT` (`+0.95%`), realized PnL `+10,049.82 USDT`, unrealized PnL `-537.98 USDT`.
- **Commissions (USDT):** `40,713.87 USDT`.
- **Max drawdown (USDT):** `29,914.29 USDT` (`2.98%`).
