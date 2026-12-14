# Supertrend-MFI Momentum with TWAP Execution

An original version 2 BYTEX strategy document (`strategy.json`) combining Supertrend directional regimes, volume-weighted Money Flow Index (MFI) confirmation, EMA(50) trend alignment, built-in 3-slice TWAP order working, and a Supertrend-anchored exit with breakeven trailing.

## Trading Idea & Rules

- **Market & Timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (Long, only when flat)**:
  1. `Supertrend(10, 3.0)` direction is bullish (`direction > 0`).
  2. `MFI(14) > 55` confirms positive volume-weighted buying pressure.
  3. Bar close is above `EMA(50)`.
  4. `risk.cooldown` (12 bars after a losing close) is clear.
- **Execution & Position Sizing**: Fixed notional of `25,000 USDT` (capped at `maxPercentOfBalance: 10%`), sliced via BYTEX's built-in **TWAP execution algorithm** (`horizonMinutes: 3`, `intervalMinutes: 1` → 3 equal child slices).
- **Exit & Risk Management (`risk.exit`)**:
  - **Stop-loss**: Anchored to `Supertrend(10, 3.0)` value minus `0.25 × ATR(14)`.
  - **Profit target**: `2.5R`.
  - **Trailing stop**: Moves to breakeven `+0.1%` lock-in after `+1R`.
  - **Time stop**: `180` bars (`timeStopBars: 180`).

## Reproducing the Run

Tested on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`) using the deterministic built-in 5,000-bar synthetic catalog:

```sh
# 1. Generate the reproducible 5,000-bar BTCUSDT catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buibuibui9527-supertrend-mfi-twap/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buibuibui9527-supertrend-mfi-twap/backtest.json --output ./reports
```

## Verified Results (`result.json`)

- **Validation**: `valid (0 warnings)`
- **Backtest Window**: `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (`5,000` 1m bars)
- **Starting Balances**: `1,000,000.00 USDT`, `10.00 BTC`
- **Total Orders / Positions**: `212` orders (3-slice TWAP child orders + protective exits), `33` positions (`33` closed, `0` open; `42.4%` win rate; `0` faulted strategies)
- **Ending Balances**: `1,000,232.09066871 USDT`, `10.000000 BTC`
- **Realized PnL**: `+232.09066871 USDT` (`+0.023%`)
- **Total Commissions**: `1,651.85384950 USDT`
- **Max Drawdown**: `822.47869547 USDT` (`0.082%`)
- **Profit Factor / Sharpe**: `1.10` / `1.22`
