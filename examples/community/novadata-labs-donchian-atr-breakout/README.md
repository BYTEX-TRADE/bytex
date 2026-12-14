# Donchian Supertrend ATR Breakout (`novadata-labs`)

Long-only volatility-filtered breakout strategy built in Bytex Strategy Document v2 JSON format (`strategy.json`).

## Trading Idea

Breakout systems on short timeframes often suffer false-breakout whipsaws during sideways regimes. This strategy requires three simultaneous conditions on a completed bar close before entering long:

1. **Structural Breakout:** The bar `close` crosses above the previous `24`-bar Donchian Channel upper band (`ind.donchian` with `excludeCurrent: true`).
2. **Trend Regime Confirmation:** `ind.supertrend` (`period: 10`, `multiplier: 2.5`) reports a bullish regime (`direction > 0`).
3. **Momentum Expansion:** `6`-bar Rate of Change (`ind.roc`) is strictly positive (`> 0.02%`).

## Market, Timeframe & Data

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (`SIM` cash account)
- **Candle Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars, evaluated on bar close)
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Dataset:** `20,000` deterministic synthetic 1-minute bars (`2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`) generated with `Bytex.Examples` (`TestData.RandomWalkBars` default seed).

## Entry, Position Sizing & Risk Rules

- **Entry (`buy`):** Market buy when `entryGate` (`cond.all`) fires and no position is open (`onlyWhenFlat: true`), inside phase `entry`.
- **Position Sizing (`riskPercent`):** Risks `1%` of account balance against the dynamic protective anchor (`supertrend:value` minus `1.0 × ATR(14)`), capped at `20%` of free quote balance (`maxPercentOfBalance: 20`).
- **Protective Exit (`protect` / `risk.exit`):**
  - **Initial Stop:** Anchored at `supertrend:value` minus `1.0 × ATR(14)`.
  - **Take Profit:** `2.5R` multiple of initial risk.
  - **Trailing Stop:** Activates after `+1.0R` unrealized profit and trails `1.5 × ATR(14)` behind bar closes.
  - **Time Stop:** Closes remaining exposure after `180` bars.
- **Starting Balances & Venue:** `1,000,000 USDT` and `0 BTC` on simulated cash venue `SIM` with default engine taker/maker commissions.

## Reproduce the Validation and Backtest

Run all commands from the repository root (`a0e400c3438e29dd0839bca6b081491c097606b2`):

```powershell
# 1. Generate the deterministic 20,000-bar synthetic catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the strategy document (standalone + against catalog)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/novadata-labs-donchian-atr-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/novadata-labs-donchian-atr-breakout/strategy.json --catalog ./catalog

# 3. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/novadata-labs-donchian-atr-breakout/backtest.json --output ./reports
```

## Reported Figures (`result.json`)

Verified identical across two consecutive backtest executions (`reports/novadata-labs-donchian-atr-breakout/result.json`):

| Metric | Value | Units / Currency |
| --- | --- | --- |
| Iterations | `20,000` | 1m bars |
| Total Orders | `557` | orders |
| Total Fills | `1,079` | fills |
| Positions | `91` (`90` closed, `1` open; `61` winners, `29` losers) | positions |
| Win Rate | `67.78%` | percent |
| Starting Account Equity | `1,000,000.00` | `USDT` |
| Final Quote Cash Balance (`USDT`) | `836,351.23` | `USDT` |
| Ending Open Base Position (`BTC`) | `2.215133` | `BTC` |
| Final Account Equity (Mark-to-Market) | `1,046,037.33` | `USDT` |
| Total PnL (`+4.60%`) | `+46,037.33` (`+45,511.53` realized, `+525.81` unrealized) | `USDT` |
| Total Commissions | `37,057.63` | `USDT` |
| Max Drawdown | `9,516.61` (`0.92%`) | `USDT` (`%`) |
| Profit Factor | `2.50` | ratio |
| Sharpe Ratio | `11.92` | annualized ratio |
| Expectancy per Trade | `508.01` | `USDT` |
