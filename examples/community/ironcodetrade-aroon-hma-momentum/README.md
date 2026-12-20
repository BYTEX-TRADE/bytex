# Aroon + HMA Slope + ADX Momentum (`ironcodetrade-aroon-hma-momentum`)

## Trading idea

Multi-confirmation momentum continuation strategy on 1-minute `SIM/BTCUSDT` spot bars using the Engine's version 2 JSON strategy document format:

- **Entry (long only, when flat):**
  1. Bar close crosses above the Hull Moving Average (`ind.hma`, period `20`) confirmed on bar close.
  2. 3-bar HMA slope (`ind.slope`, lookback `3`) is strictly positive (`> 0`).
  3. Aroon Oscillator (`ind.aroon`, period `25`) is above `30`, indicating recent new highs dominate.
  4. Average Directional Index (`ind.adx`, period `14`) is above `20`, confirming active trend strength.
- **Position sizing & risk rules:**
  - Risk-based sizing: `1.0%` of account equity per trade (`riskPercent`) anchored to `ind.atr(14)`.
  - Protective stop-loss at `1.8 * ATR(14)` below entry.
  - Take-profit target at `2.5R`.
  - Trailing stop moves to breakeven after `+1.0R`.
  - Time stop after `150` bars (2.5 hours).

## Reproduce the run

Tested on Engine commit `a0e400c` (`.NET 10.0.405`).

1. Generate the deterministic 5,000-bar sample catalog from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
```

2. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/ironcodetrade-aroon-hma-momentum/strategy.json --catalog ./catalog
```

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/ironcodetrade-aroon-hma-momentum/backtest.json --output ./reports
```

## Verified results (`result.json`)

- **Dataset:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` — 5,000 deterministic 1-minute bars (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`), starting balances `1,000,000 USDT` and `10 BTC`.
- **Positions:** 21 total (21 closed, 0 open), 448 orders, 1,333 fills.
- **Win rate:** 61.9% (13 winners, 8 losers).
- **Ending balance (USDT):** `1,012,065.16 USDT`.
- **Realized / Total PnL (USDT):** `+12,065.16 USDT` (`+1.21%`).
- **Commissions (USDT):** `41,749.47 USDT`.
- **Max drawdown (USDT):** `26,245.48 USDT` (`2.62%`).
