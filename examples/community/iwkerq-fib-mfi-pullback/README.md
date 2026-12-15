# Fibonacci MFI Pullback

A long-only, trend-aligned pullback strategy written in Bytex v2 strategy document JSON (`strategy.json`). Instead of chasing range breakouts, it waits for price in a rising trend to retrace into the 38.2%-61.8% Fibonacci discount zone of the prior completed range, then enters when volume-weighted Money Flow Index (`MFI`) reclaims momentum on bar close.

## Trading rules

- **Market and timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated on bar close (`barClose`).
- **Trend filter:**
  - 34-bar Hull Moving Average (`ind.hma`) has a positive 5-bar slope (`ind.slope > 0`).
  - 60-bar Linear Regression (`ind.linreg`) has a positive slope (`slope > 0`).
- **Pullback zone:**
  - Prior 48 completed bars (`level.range`, `excludeCurrent: true`) feed `level.fib` (`direction: "up"`).
  - Current bar close must sit inside `[fib:r618, fib:r382]` (`cond.inBand`, inclusive).
- **Entry trigger:**
  - 14-bar Money Flow Index (`ind.mfi`) crosses above `45` on bar close (`cond.cross`, `confirm: "barClose"`).
- **Position sizing:**
  - Market buy (`act.order`, `onlyWhenFlat: true`) sized via `riskPercent` (`0.75%` of free quote balance risked to `range:low`), capped at `20%` of free quote balance (`maxPercentOfBalance: 20`) so tight ranges cannot over-allocate.
- **Exit and risk controls:**
  - `risk.exit`: protective stop anchored at `range:low` minus `0.5 * ATR(14)`, profit target at `2.0R`, breakeven trail after `1.0R`, and a `180`-bar time stop.
  - `risk.cooldown`: blocks new entries for `15` bars after a losing position closes.
  - `risk.dailyLoss`: halts new entries for the rest of the UTC day if realized loss reaches `1.5%` of free quote balance.
  - **Phases:** `hunt` transitions to `manage` on `buy:filled`, and `manage` returns to `hunt` on `protect:closed`.

## Reproduce the run

Tested on Engine commit `a0e400c` (.NET `10.0.405`). The dataset is generated deterministically by the repository's own sample catalog command (`TestData.RandomWalkBars`, `seed = 7`, `startPrice = 50000`, `20000` 1-minute bars from `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`, `0.1%` maker / `0.1%` taker fees on simulated cash venue `SIM`).

Run from the repository root:

```sh
# 1. Generate the deterministic 20,000-bar synthetic catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the strategy document (structure + catalog coverage)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iwkerq-fib-mfi-pullback/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/iwkerq-fib-mfi-pullback/backtest.json --output ./reports
```

The command writes `reports/iwkerq-fib-mfi-pullback/result.json`, matching the committed `result.json`.

## Reported figures (reproducible)

All monetary figures are in **USDT** (starting balances: `1,000,000.00 USDT` and `10.00 BTC`).

| Metric | Value |
| --- | --- |
| Bars processed | 20,000 (`2025-01-01T00:01:00Z` -> `2025-01-14T21:20:00Z`) |
| Total orders | 108 |
| Positions (closed / open) | 21 (21 closed, 0 open) |
| Win rate | 57.1% (12 winners, 9 losers) |
| Final account value (USDT) | `1,003,109.56 USDT` (`10.00 BTC` unchanged) |
| Net realized PnL | `+3,109.56 USDT` (`+0.31%`) |
| Total commissions | `8,403.90 USDT` |
| Max drawdown | `5,334.51 USDT` (`0.53%`) |
| Profit factor | `1.46` |
| Sharpe / Sortino | `2.89` / `5.71` |
| Expectancy | `+148.07 USDT` per trade |
| Average trade duration | `02:23:17` |

*Note: synthetic random-walk bars are used strictly for self-contained reproducibility and do not represent live market performance.*
