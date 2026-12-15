# Keltner PSAR Volatility Breakout

Long-only breakout strategy built as a Bytex v2 strategy document (`strategy.json`). It enters on confirmed Keltner Channel upper breakouts when Parabolic SAR confirms an uptrend, the Keltner midline is rising, and normalized volatility (`ATR / close`) sits inside a controlled regime band. Positions run without a fixed profit cap, letting an ATR trailing stop capture sustained moves while a hard time stop closes stalled trades.

## Trading Logic

- **Market and timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Volatility regime filter:** `ind.math` divides `ind.atr(14)` by `bars:close` to compute dimensionless volatility (`ATR / close`). Entries are only allowed when this ratio is between `0.0011` and `0.0035`, filtering out both dead chop and extreme spike bars.
- **Trend confirmation:** `ind.psar(0.02, 0.2)` must be bullish (`direction > 0`) and the 8-bar slope of `keltner:middle` (`ind.slope`) must be strictly positive.
- **Entry trigger:** `bars:close` crosses above `keltner:upper` (`ind.keltner(34, 2.2, atrPeriod=14)`) on bar close (`cond.cross`, `confirm: barClose`).
- **Position sizing:** `act.order` market buy (`onlyWhenFlat: true`) sized via `riskPercent` (`0.25%` of free quote balance risked to `keltner:middle`), capped by `maxNotional: 25000` USDT and `maxPercentOfBalance: 5%`.
- **Exits and risk controls (`risk.exit` + guards):**
  - Initial stop: `keltner:middle` minus `1.5 * ATR(14)` (`anchor: level`, `offset: 1.5 ATR`).
  - Profit target: `none` (uncapped upside).
  - Trailing stop: once unrealized profit reaches `1.0R`, trails `3.0 * ATR(14)` behind bar close and only tightens.
  - Time stop: closes the position after `360` bars (6 hours on 1m bars).
  - Account guards: `risk.maxPositions(1)`, `risk.cooldown(20)` after losing trades, and `risk.dailyLoss(1.5%)` per UTC day.
- **Phases:** `hunt` evaluates entry conditions and transitions to `manage` on `buy:filled`; `manage` waits for `protect:closed` and transitions back to `hunt`.

## Reproduce the Backtest

Engine commit: `a0e400c` (`BYTEX 0.11.0`, `.NET 10`).

1. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iwkerq-keltner-psar-breakout/strategy.json
```

2. Generate the deterministic 20,000-bar sample catalog (`TestData.RandomWalkBars`, seed `7`, start price `50000`, `0.1%` maker/taker fees):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

3. Validate the document against the local catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iwkerq-keltner-psar-breakout/strategy.json --catalog ./catalog
```

4. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/iwkerq-keltner-psar-breakout/backtest.json --output ./reports
```

The engine writes `./reports/iwkerq-keltner-psar-breakout/result.json`, matching the committed `result.json` in this folder.

## Reported Figures

Backtest window: `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z` (20,000 1-minute bars, starting balances `1,000,000.00 USDT` and `10.00 BTC`).

| Metric | Value |
| --- | --- |
| Total orders | 134 |
| Total positions | 56 (55 closed, 1 open) |
| Win rate (closed) | 69.1% (38 winners, 17 losers) |
| Average trade duration | 3h 34m 58s |
| Starting balance (USDT) | 1,000,000.00 USDT |
| Ending balance (USDT / BTC) | 1,001,662.67 USDT / 10.015153 BTC |
| Realized PnL | +3,076.10 USDT |
| Unrealized PnL | +20.96 USDT |
| Total net PnL | +3,097.06 USDT (+0.31%) |
| Total commissions | 2,804.47 USDT |
| Maximum drawdown | 1,051.11 USDT (0.10%) |
| Sharpe ratio | 7.85 |
| Sortino ratio | 18.32 |
| Profit factor | 2.05 |
| Expectancy per closed trade | +52.68 USDT |

Note: the sample catalog is a synthetic random walk with mild positive drift, so positive metrics here demonstrate deterministic execution and risk wiring rather than live-market alpha.
