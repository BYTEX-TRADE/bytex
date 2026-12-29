# Keltner Trend-Regime Pullback

## Idea

Instead of chasing breakouts on 1-minute bars, this strategy waits for a pullback inside an existing uptrend. It enters long when price dips below the lower Keltner band and closes back above it, provided the Keltner midline (EMA 20) sits above a slower trend EMA (50) and ADX(14) confirms a directional regime (> 18).

## Market and timeframe

- Market: `bx-market:v2/SIM/BTCUSDT` (spot cash account)
- Input: 1-minute OHLCV bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)

## Entry and exit rules

Entry (all four conditions must hold on bar close while flat):
1. `bars:close` crosses above `kc:lower` (Keltner Channel: EMA 20, width 1.5 x ATR 14).
2. `kc:middle > trendEma:value` (EMA 20 > EMA 50).
3. `adx:value > 18` (ADX 14 trend-strength filter).
4. Both risk gates are open: `risk.cooldown` (12 bars after a losing exit) and `risk.dailyLoss` (3% daily realized loss cap).

Position sizing and exits:
- Sizing: `riskPercent` at 1% of account equity per trade, using the lower Keltner band minus 1.5 x ATR(14) as the stop reference.
- Stop loss: anchored to `kc:lower` minus `1.5 * ATR(14)`.
- Profit target: `2.5R`.
- Trailing stop: moves to breakeven after `1.2R`.
- Time stop: closes the position after 60 bars if neither stop nor target is hit.

## Reproduce the backtest

Tested on Bytex Engine 1.0.1 (`main`, .NET SDK 10.0.405, Debian GNU/Linux 13).

1. Generate the deterministic 5,000-bar sample catalog from the repository root:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

2. Validate the strategy document against the catalog:

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/type33dev-keltner-adx-pullback/strategy.json \
  --catalog ./catalog
```

Expected output: `Keltner Trend-Regime Pullback: valid (0 warnings)`.

3. Run the backtest:

```bash
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/type33dev-keltner-adx-pullback/backtest.json \
  --output ./reports
```

## Reference figures (USDT)

From `reports/type33dev-keltner-adx-pullback/result.json` (copied into this directory as `result.json`):

- Period: `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z` (5,000 bars)
- Starting balance: `1,000,000.00 USDT` and `10.00 BTC`
- Ending balance: `991,978.21614208 USDT` and `10.00 BTC`
- Orders: `15`
- Positions: `4` (4 closed, 0 open; 2 winners, 2 losers, 50.0% win rate)
- Realized PnL: `-8,021.78385792 USDT` (-0.80%)
- Fees: `7,910.71952396 USDT` (notice that on 1-minute simulated fills, taker fees account for nearly the entire drawdown; on wider timeframes or maker-fee schedules the cost drag drops materially)
- Max drawdown: `12,020.94839778 USDT` (1.20%)
