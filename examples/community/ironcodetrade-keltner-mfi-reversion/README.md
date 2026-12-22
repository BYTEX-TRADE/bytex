# Keltner Channel + MFI Mean Reversion (`ironcodetrade-keltner-mfi-reversion`)

## Trading idea

Volatility mean-reversion strategy on 1-minute `SIM/BTCUSDT` spot bars using the Engine's version 2 JSON strategy document format:

- **Entry (long only, when flat):**
  1. Bar close crosses back above the lower Keltner Channel band (`ind.keltner`, EMA period `20`, `k = 1.5`, ATR period `14`) confirmed on bar close.
  2. Money Flow Index (`ind.mfi`, period `14`) is below `40`, confirming volume-weighted oversold conditions.
- **Position sizing & risk rules:**
  - Risk-based sizing: `1.0%` of account equity per trade (`riskPercent`) anchored to `ind.atr(14)`.
  - Protective stop-loss at `1.5 * ATR(14)` below entry.
  - Take-profit target at `2.0R`.
  - Trailing stop moves to breakeven after `+1.0R`.
  - Time stop after `90` bars (1.5 hours).

## Reproduce the run

Tested on Engine commit `a0e400c` (`.NET 10.0.405`).

1. Generate the deterministic 5,000-bar sample catalog from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
```

2. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/ironcodetrade-keltner-mfi-reversion/strategy.json --catalog ./catalog
```

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/ironcodetrade-keltner-mfi-reversion/backtest.json --output ./reports
```

## Verified results (`result.json`)

- **Dataset:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` — 5,000 deterministic 1-minute bars (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`), starting balances `1,000,000 USDT` and `10 BTC`.
- **Positions:** 16 total (15 closed, 1 open), 383 orders, 976 fills.
- **Win rate:** 46.7% (7 winners, 8 losers).
- **Total PnL (USDT):** `-22,533.95 USDT` (`-2.25%`), realized PnL `-23,866.87 USDT`, unrealized PnL `+1,332.92 USDT`.
- **Commissions (USDT):** `30,411.04 USDT`.
- **Max drawdown (USDT):** `23,515.78 USDT` (`2.35%`).
