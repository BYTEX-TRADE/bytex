# Keltner ADX Trend Breakout (`booklover79-keltner-adx-trend`)

An original Version 2 JSON strategy document for BYTEX that combines a Keltner Channel volatility breakout with an ADX / Directional Indicator (`+DI > -DI`) trend regime filter, ATR-based risk-percentage position sizing, and a trailing take-profit / time-stop exit.

## Strategy Logic

- **Market**: `bx-market:v2/SIM/BTCUSDT`
- **Candle timeframe**: 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Entry conditions** (evaluated on bar close, only when flat):
  1. **Volatility Breakout**: `close` crosses above the upper Keltner Channel (`EMA(20) + 1.5 * ATR(14)`).
  2. **Trend Strength Filter**: `ADX(14) > 22` to avoid choppy, fee-churning sideways markets.
  3. **Bullish Directional Bias**: `+DI > -DI` from `ADX(14)`.
- **Position sizing & Risk rules**:
  - **Sizing**: `riskPercent` mode risking `1%` of account equity per trade against the initial stop level.
  - **Initial Stop**: Keltner midline (`EMA(20)`) minus `1.0 * ATR(14)`.
  - **Take Profit**: `2.5R`.
  - **Trailing Stop**: Moves stop to breakeven (`0`) once unrealized profit reaches `1.0R`.
  - **Time Stop**: Closes any remaining open position after `120` bars (`timeStopBars: 120`).

## Reproduce the Run

Tested on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` using the built-in deterministic synthetic sample dataset generator (`5000` 1-minute bars from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`).

From the repository root:

1. **Generate the sample catalog**:
   ```sh
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```

2. **Validate the strategy document** (same validator used by CI):
   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/booklover79-keltner-adx-trend/strategy.json --catalog ./catalog
   ```
   Expected output: `Keltner ADX trend breakout: valid (0 warnings)`

3. **Run the backtest**:
   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/booklover79-keltner-adx-trend/backtest.json --output ./reports
   ```

## Reported Figures (`result.json`)

Starting balances: `1,000,000.00 USDT` and `10.00 BTC` (account `SIM-001`, cash netting).

- **Period**: `2025-01-01T00:01:00.0000000Z` → `2025-01-04T11:20:00.0000000Z` (`5,000` bars)
- **Closed Positions**: `21` (`13` winners, `8` losers; `0` open at end)
- **Orders**: `585`
- **Win Rate**: `61.9%`
- **Ending Account Balance (USDT)**: `1,015,259.75 USDT` (`+15,259.75 USDT` / `+1.53%` realized PnL; `10.00 BTC` unchanged)
- **Total Fees**: `41,871.27 USDT`
- **Max Drawdown**: `19,887.98 USDT` (`1.99%`)
- **Sharpe / Sortino**: `3.71` / `7.48`
- **Profit Factor**: `1.42`
- **Expectancy**: `726.65 USDT` per closed position
